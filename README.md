<p align="center">
  <img src="Dailyring/Assets/AppIcon.png" width="96" alt="Dailyring icon">
</p>

<h1 align="center">Dailyring</h1>

<p align="center">
  Claims your free daily game rewards for you, quietly, every day.<br>
  A small Windows app. No account, no servers, no tracking.
</p>

<p align="center">
  <img src="docs/screenshots/main.png" width="720" alt="Dailyring main window">
</p>

## Supported games

| Game | What it claims |
| --- | --- |
| Genshin Impact | HoYoLAB daily check-in |
| Marvel Snap | Free daily reward from the web shop |

## How it works

- You sign in once on each game's own website, inside the app's private browser. Your password goes only to that game.
- Every hour at :05 a Windows scheduled task runs Dailyring in the background with no window. It only opens a game's page when there's a reward to claim.
- You get a Windows notification only when a game needs you (for example, to sign in again).
- While it's open, Dailyring has an icon in the system tray. Minimizing hides the window there (you can turn this off), and **Start with Windows** opens it in the tray when you sign in.
- Sign-ins and history are kept only on your PC, in `%LOCALAPPDATA%\Dailyring`.

<p align="center">
  <img src="docs/screenshots/settings.png" width="720" alt="Dailyring settings">
</p>

## Requirements

- Windows 10 (1809) or later, x64
- [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)
- Microsoft Edge WebView2 Runtime (already on Windows 11)

## Build and run

Needs the .NET 10 SDK.

```powershell
dotnet publish Dailyring -c Release -o App
.\App\Dailyring.exe
```

Run it from the folder you want to keep it in: the background task and the startup entry point at that `.exe`. Turn on **Check in automatically** to create the task, and **Start with Windows** to add Dailyring to your startup apps; turning either off removes it again.

## Disclaimer

Dailyring is an unofficial fan project. It isn't affiliated with or endorsed by HoYoverse, Second Dinner or Marvel. Game names and icons belong to their owners.
