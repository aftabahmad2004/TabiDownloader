[Setup]
AppId={{9B6F2C51-3D0E-4A7B-9C62-7E1A5D4F8B20}
AppName=Tabi Downloader
AppVersion=0.3.0
DefaultDirName={autopf}\Tabi Downloader
DefaultGroupName=Tabi Downloader
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputBaseFilename=TabiDownloader-Setup
SetupIconFile=..\src\Tabi.App\tabi.ico
UninstallDisplayIcon={app}\TabiDownloader.exe
Compression=lzma2
SolidCompression=yes

[Files]
Source: "..\publish\*"; DestDir: "{app}"; Flags: recursesubdirs ignoreversion; Excludes: "*.pdb"

[Icons]
Name: "{group}\Tabi Downloader"; Filename: "{app}\TabiDownloader.exe"
Name: "{autodesktop}\Tabi Downloader"; Filename: "{app}\TabiDownloader.exe"; Tasks: desktopicon

[Tasks]
Name: desktopicon; Description: "Create a desktop shortcut"; Flags: unchecked

[Registry]
Root: HKCU; Subkey: "Software\Classes\tabi"; ValueType: string; ValueData: "URL:Tabi Downloader"; Flags: uninsdeletekey
Root: HKCU; Subkey: "Software\Classes\tabi"; ValueType: string; ValueName: "URL Protocol"; ValueData: ""
Root: HKCU; Subkey: "Software\Classes\tabi\shell\open\command"; ValueType: string; ValueData: """{app}\TabiDownloader.exe"" ""%1"""

Root: HKCU; Subkey: "Software\Google\Chrome\NativeMessagingHosts\com.tabi.downloader"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\Microsoft\Edge\NativeMessagingHosts\com.tabi.downloader"; Flags: uninsdeletekey dontcreatekey
Root: HKCU; Subkey: "Software\BraveSoftware\Brave-Browser\NativeMessagingHosts\com.tabi.downloader"; Flags: uninsdeletekey dontcreatekey

[Run]
Filename: "{app}\TabiDownloader.exe"; Description: "Start Tabi Downloader"; Flags: nowait postinstall skipifsilent
