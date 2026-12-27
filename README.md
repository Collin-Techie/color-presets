# Color Presets

Switch your screen colors with a hotkey on Windows. Each preset has its own brightness, contrast, gamma, digital vibrance and hue, using the same scales as NVIDIA Control Panel.

## Install

1. Download `ColorPresetsSetup.exe` from the [latest release](../../releases/latest).
2. Open it and click **Install**. It installs for your user only and doesn't need administrator rights.

You need 64-bit Windows 10 or 11 and an NVIDIA graphics card.

### Windows may show a warning

The installer isn't code signed yet, so Windows may say "Windows protected your PC". That screen means Windows doesn't recognize the file yet. If you trust this project, choose **More info**, then **Run anyway**. If you'd rather not, you can read the source and build it yourself (see below).

## Use

- **Normal** is created the first time you open the app, from your own NVIDIA Control Panel colors. You can change it, and **Back to original** undoes that.
- **See in dark** is a bright preset with gamma at 2.80.
- **New preset** adds your own. Name it, click the **Key** button, press a key, then move the sliders.
- **Monitor to change** picks one monitor or all of them.
- Closing the window keeps the app running by the clock so your keys keep working. Right-click the icon there and choose **Exit** to quit.

| Preset | Default key |
|---|---|
| Normal | Ctrl + Alt + 1 |
| See in dark | Ctrl + Alt + 2 |

## Good to know

- With HDR on, brightness, contrast and gamma may look wrong or do nothing.
- Some games reset screen colors when they start. Press your key again.
- The app changes display settings only and doesn't touch game files or memory. Anti-cheat rules differ between games, so check yours if you're unsure.
- Vibrance, hue and the control panel's saved values use undocumented NVIDIA features, so a driver update could break them.
- The app doesn't connect to the internet. Your presets are saved in `%APPDATA%\ColorPresets`.

## Uninstall

Go to **Settings > Apps > Installed apps**, find **Color Presets** and choose **Uninstall**.

## Build it yourself

It uses the compiler that comes with Windows, so there's nothing to install:

```powershell
powershell -ExecutionPolicy Bypass -File build.ps1
```

The app and installer are created in `dist`.

Not affiliated with or endorsed by NVIDIA.

## License

[MIT](LICENSE)
