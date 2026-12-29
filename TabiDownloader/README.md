# Tabi Downloader 0.1

Windows 10/11 download manager. C#, .NET 10, WPF, SQLite. No NuGet packages.

.NET 10 is used instead of .NET 9 because it is the current long-term support release.

## Build with GitHub (nothing to install)

1. Create a new GitHub repository.
2. Upload the contents of this folder. Make sure `.github/workflows/build.yml` is included: folders that start with a dot are hidden in some file managers. If it is missing, use **Add file > Create new file**, type that path and paste the content.
3. Open the **Actions** tab and wait for **Build** to finish.
4. Download `TabiDownloader-setup` or `TabiDownloader-portable` from the run page.

## Build on your own PC

Install the .NET 10 SDK, then:

    dotnet run --project tests/Tabi.Core.Tests
    dotnet run --project src/Tabi.App

The installer needs Inno Setup 6.3 or newer (`installer/tabi.iss`), after publishing to `publish/`.

## Structure

    src/Tabi.Core    download engine, queue, SQLite storage (no UI code)
    src/Tabi.App     WPF interface (MVVM)
    tests            engine tests against a local server
    installer        Inno Setup script

## What works in 0.1

- HTTP and HTTPS, multiple connections with dynamic splitting of slow parts
- Pause, resume after restart, automatic retry, redirect handling
- Queue, scheduled start, total and per-download speed limits, SHA-256 check
- Basic authentication, cookies, User-Agent
- History in SQLite, search, dashboard, dark theme
- Sleep or shut down when finished
- Downloaded files are marked as from the internet, so SmartScreen still checks them

## Not built yet

Browser extensions and floating button, video and HLS/DASH detection, FTP, mirror URLs,
proxy settings (the Windows system proxy is used), toast notifications, priorities,
light theme, languages, auto update, start with Windows, recycle bin,
low disk space and network lost alerts, category view and icons, Stop as separate from Pause,
Browser, Videos, History and Recycle Bin pages, notifications and profile buttons, animations and blur.

## Notes

- Passwords and cookies are never saved. After restarting the app, a download that needs them will fail; remove it and add it again.
- Scheduled downloads start only while the app is open.
- Servers without range support cannot resume, so those downloads restart from zero.
- Data is in `%LOCALAPPDATA%\TabiDownloader\tabi.db`.
- The installer is unsigned, so Windows SmartScreen will warn about it.
