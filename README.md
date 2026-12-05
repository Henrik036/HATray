# HATray

En liten Windows-app i aktivitetsfältet (system tray) med upp till 4 knappar kopplade till Home Assistant.

- Varje knapp får en egen ikon med sin siffra 1–4: **grön** = på, **grå** = av, **röd** = fel eller ingen anslutning.
- **Vänsterklick** slår på eller av knappen.
- **Högerklick** visar alla knappar, inställningar, "Starta med Windows" och Avsluta.
- Varje knapp kan vara en **på/av-knapp** eller **endast indikering** (visar läget men går inte att växla).
- Appen hämtar läget från Home Assistant med jämna mellanrum (5 sekunder som standard).
- Fungerar med `input_boolean`, `switch`, `light`, `fan`, `binary_sensor` (indikering) med flera.
- En enda liten exe-fil som inte kräver någon installation och använder .NET Framework 4.x, som redan finns i Windows 10 och 11.

## Kom igång

1. **Skapa en hjälpare i Home Assistant** (valfritt): Inställningar → Enheter och tjänster → Hjälpare → Skapa hjälpare → *Växla*.
2. **Skapa en token:** Profil → Säkerhet → *Long-lived access tokens* → Skapa token.
3. **Starta `HATray.exe`** och fyll i URL, token och entity ID för de knappar du vill använda. Tryck **Testa** och sedan **Spara**.

### Exempel på automation

```yaml
triggers:
  - trigger: state
    entity_id: input_boolean.windows_knapp
    to: "on"
actions:
  - action: light.turn_on
    target:
      entity_id: light.vardagsrum
```

## Inställningar

Inställningarna sparas i `%APPDATA%\HATray\config.ini`. Din token krypteras med Windows DPAPI och kan bara läsas av ditt Windows-konto på den datorn. Radera filen om du vill börja om från början.

## Bygga själv

```bat
build.cmd
```

`build.cmd` använder `csc.exe` från .NET Framework, som redan finns i Windows. Du behöver inte installera något SDK.
