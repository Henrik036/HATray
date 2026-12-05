// HATray - Windows tray-app med upp till 4 på/av-knappar kopplade till Home Assistant.
// Bygg: build.cmd (använder csc.exe som finns i .NET Framework 4.x på alla Windows)
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace HATray
{
    class ButtonConfig
    {
        public string EntityId = "";
        public string Name = "";
        public bool ReadOnly;   // endast indikering, går inte att växla
        public bool IsSet { get { return EntityId.Contains("."); } }
    }

    class Config
    {
        public const int MaxButtons = 4;

        public string Url = "http://homeassistant.local:8123";
        public string Token = "";
        public int PollSeconds = 5;
        public ButtonConfig[] Buttons = Enumerable.Range(0, MaxButtons).Select(i => new ButtonConfig()).ToArray();

        static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HATray"); }
        }
        static string FilePath { get { return Path.Combine(Dir, "config.ini"); } }

        public bool IsConnectionSet { get { return Url.Length > 0 && Token.Length > 0; } }
        public IEnumerable<int> ActiveSlots
        {
            get { return Enumerable.Range(0, MaxButtons).Where(i => Buttons[i].IsSet); }
        }

        public static Config Load()
        {
            var c = new Config();
            if (!File.Exists(FilePath))
            {
                c.Buttons[0].EntityId = "input_boolean.windows_knapp";
                return c;
            }
            foreach (var line in File.ReadAllLines(FilePath))
            {
                int i = line.IndexOf('=');
                if (i < 0) continue;
                string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                int n;
                if (k == "url") c.Url = v;
                else if (k == "entity_id") c.Buttons[0].EntityId = v; // äldre format med en knapp
                else if (k.StartsWith("entity_id_") && int.TryParse(k.Substring(10), out n) && n >= 1 && n <= MaxButtons)
                    c.Buttons[n - 1].EntityId = v;
                else if (k.StartsWith("name_") && int.TryParse(k.Substring(5), out n) && n >= 1 && n <= MaxButtons)
                    c.Buttons[n - 1].Name = v;
                else if (k.StartsWith("readonly_") && int.TryParse(k.Substring(9), out n) && n >= 1 && n <= MaxButtons)
                    c.Buttons[n - 1].ReadOnly = v == "1";
                else if (k == "poll_seconds") int.TryParse(v, out c.PollSeconds);
                else if (k == "token")
                {
                    try
                    {
                        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(v), null, DataProtectionScope.CurrentUser);
                        c.Token = Encoding.UTF8.GetString(bytes);
                    }
                    catch { c.Token = ""; }
                }
            }
            if (c.PollSeconds < 1) c.PollSeconds = 5;
            return c;
        }

        public void Save()
        {
            Directory.CreateDirectory(Dir);
            // Token krypteras med Windows DPAPI så att bara din användare kan läsa den.
            string enc = Convert.ToBase64String(
                ProtectedData.Protect(Encoding.UTF8.GetBytes(Token), null, DataProtectionScope.CurrentUser));
            var lines = new List<string> {
                "url=" + Url.TrimEnd('/'),
                "poll_seconds=" + PollSeconds,
                "token=" + enc
            };
            for (int i = 0; i < MaxButtons; i++)
            {
                lines.Add("entity_id_" + (i + 1) + "=" + Buttons[i].EntityId);
                lines.Add("name_" + (i + 1) + "=" + Buttons[i].Name);
                lines.Add("readonly_" + (i + 1) + "=" + (Buttons[i].ReadOnly ? "1" : "0"));
            }
            File.WriteAllLines(FilePath, lines);
        }
    }

    class HaClient
    {
        readonly Config cfg;
        readonly JavaScriptSerializer json = new JavaScriptSerializer();

        public HaClient(Config cfg) { this.cfg = cfg; }

        WebClient NewClient()
        {
            var wc = new WebClient { Encoding = Encoding.UTF8 };
            wc.Headers[HttpRequestHeader.Authorization] = "Bearer " + cfg.Token;
            wc.Headers[HttpRequestHeader.ContentType] = "application/json";
            return wc;
        }

        public Dictionary<string, object> GetState(string entityId)
        {
            using (var wc = NewClient())
            {
                string body = wc.DownloadString(cfg.Url.TrimEnd('/') + "/api/states/" + entityId);
                return json.Deserialize<Dictionary<string, object>>(body);
            }
        }

        public void SetOn(string entityId, bool on)
        {
            // homeassistant.turn_on/off fungerar för input_boolean, switch, light, fan m.m.
            string service = on ? "turn_on" : "turn_off";
            using (var wc = NewClient())
            {
                wc.UploadString(cfg.Url.TrimEnd('/') + "/api/services/homeassistant/" + service,
                    json.Serialize(new Dictionary<string, object> { { "entity_id", entityId } }));
            }
        }

        public static string ErrorText(Exception ex)
        {
            var e = ex is AggregateException ? ex.GetBaseException() : ex;
            var we = e as WebException;
            if (we != null && we.Response is HttpWebResponse)
            {
                var code = (int)((HttpWebResponse)we.Response).StatusCode;
                if (code == 401) return "Ogiltig token (401)";
                if (code == 404) return "Entiteten finns inte (404)";
                return "HTTP " + code;
            }
            return e.Message;
        }
    }

    // En knapp = en egen ikon i aktivitetsfältet.
    class Slot
    {
        public int Number;              // 1-4
        public string EntityId;
        public string CustomName;
        public bool ReadOnly;
        public string FriendlyName;
        public bool? State;             // null = okänt/fel
        public string Error;
        public bool Busy;
        public NotifyIcon Tray;
        public Icon IconOn, IconOff, IconError;

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(CustomName)) return CustomName;
                return FriendlyName ?? EntityId;
            }
        }
    }

    class TrayApp : ApplicationContext
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string AppName = "HATray";

        static readonly Color GreenOn = Color.FromArgb(46, 204, 113);
        static readonly Color GrayOff = Color.FromArgb(120, 120, 120);
        static readonly Color RedErr = Color.FromArgb(231, 76, 60);

        Config cfg;
        readonly List<Slot> slots = new List<Slot>();
        NotifyIcon setupTray;           // visas bara när inga knappar är konfigurerade
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Timer timer = new Timer();

        public TrayApp()
        {
            menu.Opening += delegate { BuildMenu(); };
            timer.Tick += delegate { RefreshAll(); };

            cfg = Config.Load();
            if (!cfg.IsConnectionSet || !cfg.ActiveSlots.Any()) ShowSettings();
            else Rebuild();
        }

        void Rebuild()
        {
            timer.Stop();
            foreach (var s in slots) DisposeSlot(s);
            slots.Clear();
            if (setupTray != null) { setupTray.Visible = false; setupTray.Dispose(); setupTray = null; }

            foreach (int i in cfg.ActiveSlots)
            {
                var b = cfg.Buttons[i];
                var s = new Slot
                {
                    Number = i + 1,
                    EntityId = b.EntityId,
                    CustomName = b.Name,
                    ReadOnly = b.ReadOnly,
                    IconOn = MakeIcon(GreenOn, i + 1),
                    IconOff = MakeIcon(GrayOff, i + 1),
                    IconError = MakeIcon(RedErr, i + 1),
                    Tray = new NotifyIcon()
                };
                s.Tray.Icon = s.IconOff;
                s.Tray.Text = Trim63(s.DisplayName);
                s.Tray.ContextMenuStrip = menu;
                s.Tray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) Toggle(s); };
                s.Tray.Visible = true;
                slots.Add(s);
            }

            if (slots.Count == 0)
            {
                setupTray = new NotifyIcon
                {
                    Icon = MakeIcon(GrayOff, 0),
                    Text = "HATray – inga knappar konfigurerade",
                    ContextMenuStrip = menu,
                    Visible = true
                };
                setupTray.MouseClick += (o, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
                return;
            }

            timer.Interval = cfg.PollSeconds * 1000;
            timer.Start();
            RefreshAll();
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            foreach (var s in slots)
            {
                var slot = s;
                string label = s.Number + ". " + s.DisplayName + "  –  " +
                    (s.State == null ? "fel" : s.State.Value ? "PÅ" : "AV") +
                    (s.ReadOnly ? "  (indikering)" : "");
                var item = new ToolStripMenuItem(label)
                {
                    Checked = s.State == true,
                    Image = (s.State == null ? s.IconError : s.State.Value ? s.IconOn : s.IconOff).ToBitmap(),
                    ToolTipText = s.Error ?? s.EntityId
                };
                item.Click += delegate { Toggle(slot); };
                menu.Items.Add(item);
            }
            if (slots.Count > 0) menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Inställningar...", null, delegate { ShowSettings(); });
            var autostart = new ToolStripMenuItem("Starta med Windows") { Checked = IsAutostart() };
            autostart.Click += delegate { SetAutostart(!IsAutostart()); };
            menu.Items.Add(autostart);
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("Avsluta", null, delegate { ExitThread(); });
        }

        void RefreshAll()
        {
            foreach (var s in slots) Refresh(s);
        }

        void Refresh(Slot s)
        {
            if (s.Busy) return;
            s.Busy = true;
            var client = new HaClient(cfg);
            string entity = s.EntityId;
            Task.Run(() => client.GetState(entity)).ContinueWith(t =>
            {
                s.Busy = false;
                if (!slots.Contains(s)) return; // knappen togs bort under tiden
                if (t.IsFaulted) { ShowError(s, HaClient.ErrorText(t.Exception)); return; }
                var st = t.Result;
                object attrsObj;
                if (st.TryGetValue("attributes", out attrsObj))
                {
                    var attrs = attrsObj as Dictionary<string, object>;
                    object fn;
                    if (attrs != null && attrs.TryGetValue("friendly_name", out fn) && fn != null) s.FriendlyName = fn.ToString();
                }
                string state = Convert.ToString(st["state"]);
                if (state == "on") UpdateUi(s, true);
                else if (state == "off") UpdateUi(s, false);
                else ShowError(s, state);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        void Toggle(Slot s)
        {
            if (s.ReadOnly || s.State == null) { Refresh(s); return; }
            bool target = !s.State.Value;
            UpdateUi(s, target); // optimistisk uppdatering
            var client = new HaClient(cfg);
            string entity = s.EntityId;
            Task.Run(() => client.SetOn(entity, target)).ContinueWith(t =>
            {
                if (!slots.Contains(s)) return;
                if (t.IsFaulted)
                {
                    s.Tray.ShowBalloonTip(3000, s.DisplayName, "Kunde inte ändra: " + HaClient.ErrorText(t.Exception), ToolTipIcon.Error);
                }
                Refresh(s);
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }

        static void UpdateUi(Slot s, bool on)
        {
            s.State = on;
            s.Error = null;
            s.Tray.Icon = on ? s.IconOn : s.IconOff;
            s.Tray.Text = Trim63(s.DisplayName + ": " + (on ? "PÅ" : "AV"));
        }

        static void ShowError(Slot s, string msg)
        {
            s.State = null;
            s.Error = msg;
            s.Tray.Icon = s.IconError;
            s.Tray.Text = Trim63(s.DisplayName + ": " + msg);
        }

        static string Trim63(string s) { return s.Length > 63 ? s.Substring(0, 63) : s; }

        void ShowSettings()
        {
            using (var f = new SettingsForm(cfg))
            {
                if (f.ShowDialog() == DialogResult.OK)
                {
                    cfg = f.Result;
                    cfg.Save();
                }
            }
            Rebuild();
        }

        static bool IsAutostart()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
                return k != null && k.GetValue(AppName) != null;
        }

        static void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                else k.DeleteValue(AppName, false);
            }
        }

        // Rund ikon med knappens nummer (0 = power-symbol).
        static Icon MakeIcon(Color c, int number)
        {
            var bmp = new Bitmap(32, 32);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(c)) g.FillEllipse(b, 1, 1, 30, 30);
                if (number > 0)
                {
                    using (var font = new Font("Segoe UI", 17f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        g.DrawString(number.ToString(), font, Brushes.White, new RectangleF(0, 1, 32, 32), sf);
                }
                else
                {
                    using (var p = new Pen(Color.White, 3.2f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        g.DrawArc(p, 9, 9, 14, 14, -60, 300);
                        g.DrawLine(p, 16, 6.5f, 16, 15);
                    }
                }
            }
            return Icon.FromHandle(bmp.GetHicon());
        }

        static void DisposeSlot(Slot s)
        {
            s.Tray.Visible = false;
            s.Tray.Dispose();
        }

        protected override void ExitThreadCore()
        {
            timer.Stop();
            foreach (var s in slots) DisposeSlot(s);
            if (setupTray != null) { setupTray.Visible = false; setupTray.Dispose(); }
            base.ExitThreadCore();
        }
    }

    class SettingsForm : Form
    {
        readonly TextBox url = new TextBox(), token = new TextBox();
        readonly NumericUpDown poll = new NumericUpDown { Minimum = 1, Maximum = 3600 };
        readonly TextBox[] entities = new TextBox[Config.MaxButtons];
        readonly TextBox[] names = new TextBox[Config.MaxButtons];
        readonly ComboBox[] modes = new ComboBox[Config.MaxButtons];
        public Config Result;

        public SettingsForm(Config c)
        {
            Text = "HATray – Inställningar";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(630, 400);

            url.Text = c.Url; token.Text = c.Token; poll.Value = c.PollSeconds;
            token.UseSystemPasswordChar = true;

            int y = 15;
            AddRow("Home Assistant-URL:", url, ref y);
            AddRow("Long-lived token:", token, ref y);
            AddRow("Uppdatera (sek):", poll, ref y);
            poll.Width = 80;

            Controls.Add(new Label
            {
                Text = "Token skapas i HA under Profil → Säkerhet → Long-lived access tokens.",
                Left = 15, Top = y - 5, Width = 600, ForeColor = SystemColors.GrayText
            });
            y += 22;

            var bold = new Font(Font, FontStyle.Bold);
            Controls.Add(new Label { Text = "Entity ID", Left = 80, Top = y, Width = 230, Font = bold });
            Controls.Add(new Label { Text = "Namn (valfritt)", Left = 320, Top = y, Width = 150, Font = bold });
            Controls.Add(new Label { Text = "Funktion", Left = 480, Top = y, Width = 135, Font = bold });
            y += 22;
            for (int i = 0; i < Config.MaxButtons; i++)
            {
                Controls.Add(new Label { Text = "Knapp " + (i + 1) + ":", Left = 15, Top = y + 3, Width = 65 });
                entities[i] = new TextBox { Left = 80, Top = y, Width = 230, Text = c.Buttons[i].EntityId };
                names[i] = new TextBox { Left = 320, Top = y, Width = 150, Text = c.Buttons[i].Name };
                modes[i] = new ComboBox { Left = 480, Top = y, Width = 135, DropDownStyle = ComboBoxStyle.DropDownList };
                modes[i].Items.AddRange(new object[] { "På/av-knapp", "Endast indikering" });
                modes[i].SelectedIndex = c.Buttons[i].ReadOnly ? 1 : 0;
                Controls.Add(entities[i]);
                Controls.Add(names[i]);
                Controls.Add(modes[i]);
                y += 32;
            }
            Controls.Add(new Label
            {
                Text = "Lämna entity ID tomt för knappar du inte vill använda. \"Endast indikering\" visar läget men går inte att klicka om.",
                Left = 15, Top = y, Width = 600, Height = 34, ForeColor = SystemColors.GrayText
            });

            var test = new Button { Text = "Testa", Left = 15, Top = 360, Width = 80 };
            var ok = new Button { Text = "Spara", Left = 445, Top = 360, Width = 80 };
            var cancel = new Button { Text = "Avbryt", Left = 535, Top = 360, Width = 80, DialogResult = DialogResult.Cancel };
            test.Click += delegate { Test(); };
            ok.Click += delegate { Result = Build(); DialogResult = DialogResult.OK; };
            Controls.AddRange(new Control[] { test, ok, cancel });
            AcceptButton = ok; CancelButton = cancel;
        }

        void AddRow(string label, Control box, ref int y)
        {
            Controls.Add(new Label { Text = label, Left = 15, Top = y + 3, Width = 130 });
            box.Left = 150; box.Top = y; box.Width = 465;
            Controls.Add(box);
            y += 35;
        }

        Config Build()
        {
            var c = new Config
            {
                Url = url.Text.Trim().TrimEnd('/'),
                Token = token.Text.Trim(),
                PollSeconds = (int)poll.Value
            };
            for (int i = 0; i < Config.MaxButtons; i++)
            {
                c.Buttons[i].EntityId = entities[i].Text.Trim();
                c.Buttons[i].Name = names[i].Text.Trim();
                c.Buttons[i].ReadOnly = modes[i].SelectedIndex == 1;
            }
            return c;
        }

        void Test()
        {
            var c = Build();
            var client = new HaClient(c);
            var sb = new StringBuilder();
            bool allOk = true;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (!c.ActiveSlots.Any())
                {
                    sb.AppendLine("Ingen knapp har ett entity ID.");
                    allOk = false;
                }
                foreach (int i in c.ActiveSlots)
                {
                    string id = c.Buttons[i].EntityId;
                    try
                    {
                        var st = client.GetState(id);
                        sb.AppendLine("Knapp " + (i + 1) + " (" + id + "): OK – " + st["state"]);
                    }
                    catch (Exception ex)
                    {
                        allOk = false;
                        sb.AppendLine("Knapp " + (i + 1) + " (" + id + "): " + HaClient.ErrorText(ex));
                    }
                }
            }
            finally { Cursor = Cursors.Default; }
            MessageBox.Show(this, sb.ToString(), "HATray", MessageBoxButtons.OK,
                allOk ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            bool created;
            using (new System.Threading.Mutex(true, "HATray_SingleInstance", out created))
            {
                if (!created) return;
                ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new TrayApp());
            }
        }
    }
}
