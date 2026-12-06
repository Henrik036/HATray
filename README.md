# HATray

A small Windows system tray app with up to 4 buttons connected to Home Assistant.

- Each button gets its own tray icon showing its number 1–4: **green** = on, **gray** = off, **red** = error or no connection.
- **Left-click** turns the button on or off.
- **Right-click** shows all buttons, settings, "Start with Windows" and Exit.
- Each button can be an **on/off button** or **indicator only** (shows the state but cannot be toggled).
- The app polls Home Assistant for state at a regular interval (every 5 seconds by default).
- Works with `input_boolean`, `switch`, `light`, `fan`, `binary_sensor` (as indicator) and more.
- A single small exe file with no installation required. It uses .NET Framework 4.x, which is already included in Windows 10 and 11.

> The app's user interface is in Swedish.

## Getting started

1. **Create a helper in Home Assistant** (optional): Settings → Devices & services → Helpers → Create helper → *Toggle*.
2. **Create a token:** Profile → Security → *Long-lived access tokens* → Create token.
3. **Start `HATray.exe`** and enter the URL, token and the entity ID of each button you want to use. Click **Testa** (Test), then **Spara** (Save).

### Example automation

```yaml
triggers:
  - trigger: state
    entity_id: input_boolean.windows_knapp
    to: "on"
actions:
  - action: light.turn_on
    target:
      entity_id: light.living_room
```

## Settings

Settings are stored in `%APPDATA%\HATray\config.ini`. Your token is encrypted with Windows DPAPI and can only be read by your Windows account on that computer. Delete the file to start over from scratch.

## Building

```bat
build.cmd
```

`build.cmd` uses `csc.exe` from .NET Framework, which is already included in Windows. No SDK needs to be installed.

## License

[Apache License 2.0](LICENSE)
