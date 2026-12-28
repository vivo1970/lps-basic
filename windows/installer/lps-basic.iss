; Live Photo Show Basic - Windows installer (Inno Setup 6).
; Built by windows\build-installer.ps1 (after windows\build.ps1), which passes:
;   /DAppVersion=x.y.z  /DDist=<folder with LPS-Basic.exe>  /DRepo=<repository root>  /DOutputDir=<folder>
;   /DSmallImage=<bmp list>  /DLargeImage=<bmp list>
;
; What the installer does (each step is shown before "Install"; the user never has to type anything):
;   - copies LPS-Basic.exe, setup-network.ps1, the user guide and the license to C:\Program Files\LPS-Basic;
;   - creates C:\ProgramData\LPS-Basic (writable by the users of the PC) with the settings file lps-basic.ini,
;     made by the program itself (it gets its own settings page password); an existing file is kept;
;   - adds the Windows Firewall rule "Live Photo Show Basic" for the program (task, checked by default);
;   - Start menu shortcuts (program, settings file, user guide) and, if chosen, a desktop shortcut.
; Uninstalling removes the program, the shortcuts and the firewall rule; the settings file and the photos are kept.

#ifndef AppVersion
  #error Pass /DAppVersion=x.y.z (windows\build-installer.ps1 does)
#endif
#ifndef Dist
  #define Dist "..\dist"
#endif
#ifndef Repo
  #define Repo "..\.."
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

#define AppName "Live Photo Show Basic"
#define ExeName "LPS-Basic.exe"
#define RuleName "Live Photo Show Basic"
#define GuideUrl "https://github.com/vivo1970/lps-basic/blob/main/docs/WINDOWS-USER-GUIDE.md"

[Setup]
AppId={{542C26E6-21B3-41CB-8F6C-09B101833E3D}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=Andrea Vivoda
AppPublisherURL=https://www.andreavivoda.com/
AppSupportURL=https://github.com/vivo1970/lps-basic
AppUpdatesURL=https://github.com/vivo1970/lps-basic/releases
AppCopyright=Copyright (c) 2026 Andrea Vivoda
VersionInfoVersion={#AppVersion}.0
DefaultDirName={autopf}\LPS-Basic
DisableDirPage=yes
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
DisableWelcomePage=no
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0
; the program keeps a global mutex while it runs: the installer asks to close it first
#ifndef NoAppMutex
AppMutex=Global\LpsBasic.SingleInstance
#endif
CloseApplications=no
OutputDir={#OutputDir}
OutputBaseFilename=LPS-Basic-{#AppVersion}-windows-setup
SetupIconFile={#Repo}\windows\app.ico
UninstallDisplayIcon={app}\{#ExeName}
UninstallDisplayName={#AppName}
WizardStyle=modern
#ifdef SmallImage
WizardSmallImageFile={#SmallImage}
#endif
#ifdef LargeImage
WizardImageFile={#LargeImage}
#endif
Compression=lzma2/max
SolidCompression=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
en.NetworkGroup=Network:
en.FirewallTask=Allow the camera to connect to this PC (Windows Firewall rule for the FTP and DHCP servers of Live Photo Show Basic)
en.SettingsIcon=Live Photo Show Basic settings file
en.GuideIcon=Live Photo Show Basic user guide
en.FirewallStatus=Adding the Windows Firewall rule...
en.SettingsStatus=Creating the settings file...

[Tasks]
Name: "firewall"; Description: "{cm:FirewallTask}"; GroupDescription: "{cm:NetworkGroup}"
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Dirs]
; the settings page in the browser and Notepad save the file as the user who runs the program
Name: "{commonappdata}\LPS-Basic"; Permissions: users-modify; Flags: uninsneveruninstall

[Files]
Source: "{#Dist}\{#ExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Dist}\setup-network.ps1"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Dist}\WINDOWS-USER-GUIDE.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Repo}\LICENSE"; DestDir: "{app}"; DestName: "LICENSE.txt"; Flags: ignoreversion

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#ExeName}"
Name: "{group}\{cm:SettingsIcon}"; Filename: "{sys}\notepad.exe"; Parameters: """{commonappdata}\LPS-Basic\lps-basic.ini"""
Name: "{group}\{cm:GuideIcon}"; Filename: "{#GuideUrl}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#ExeName}"; Tasks: desktopicon

[Run]
; a rule left by an earlier installation of this program is replaced (a rule of a copy elsewhere is not touched)
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#RuleName}"" program=""{app}\{#ExeName}"""; Flags: runhidden; Tasks: firewall; StatusMsg: "{cm:FirewallStatus}"
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall add rule name=""{#RuleName}"" description=""FTP and DHCP servers of Live Photo Show Basic"" dir=in action=allow program=""{app}\{#ExeName}"" profile=any enable=yes"; Flags: runhidden; Tasks: firewall; StatusMsg: "{cm:FirewallStatus}"
Filename: "{app}\{#ExeName}"; Parameters: "--create-config"; Flags: runhidden; StatusMsg: "{cm:SettingsStatus}"
Filename: "{app}\{#ExeName}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent runasoriginaluser

[UninstallRun]
Filename: "{sys}\netsh.exe"; Parameters: "advfirewall firewall delete rule name=""{#RuleName}"" program=""{app}\{#ExeName}"""; Flags: runhidden; RunOnceId: "DeleteFirewallRule"

[Messages]
en.WelcomeLabel2=This will install [name/ver] on your computer.%n%nLive Photo Show Basic shows on this PC's screen the photos that the camera sends by FTP.%n%nThe program is installed in Program Files; its settings file lps-basic.ini is kept in C:\ProgramData\LPS-Basic, the received photos in your Pictures\LPS-Basic folder.%n%nYou will be asked for confirmation before anything is changed.

[Code]
// Links on the Welcome page: project, e-mail, website (opened as the user who started the installer, not as admin)
procedure OpenLink(const Url: String);
var
  ErrorCode: Integer;
begin
  ShellExecAsOriginalUser('open', Url, '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
end;

procedure GitHubClick(Sender: TObject); begin OpenLink('https://github.com/vivo1970/lps-basic'); end;
procedure MailClick(Sender: TObject); begin OpenLink('mailto:info@andreavivoda.com'); end;
procedure WebsiteClick(Sender: TObject); begin OpenLink('https://www.andreavivoda.com/'); end;

// One line "Label: link" (Label may be empty); returns the top of the next line
function AddLinkLine(const LabelText, LinkText: String; Top: Integer; Handler: TNotifyEvent): Integer;
var
  Lbl, Link: TNewStaticText;
  Left: Integer;
begin
  Left := WizardForm.WelcomeLabel2.Left;
  if LabelText <> '' then
  begin
    Lbl := TNewStaticText.Create(WizardForm);
    Lbl.Parent := WizardForm.WelcomePage;
    Lbl.Left := Left;
    Lbl.Top := Top;
    Lbl.Caption := LabelText;
    Left := Lbl.Left + Lbl.Width + ScaleX(4);
  end;
  Link := TNewStaticText.Create(WizardForm);
  Link.Parent := WizardForm.WelcomePage;
  Link.Left := Left;
  Link.Top := Top;
  Link.Caption := LinkText;
  Link.Font.Color := clBlue;
  Link.Font.Style := [fsUnderline];
  Link.Cursor := crHand;
  Link.OnClick := Handler;
  Result := Top + Link.Height + ScaleY(6);
end;

procedure InitializeWizard;
var
  Top, P: Integer;
  Text, ClickNext: String;
  Last: TNewStaticText;
begin
  // the links go before "Click Next to continue", which Inno Setup puts at the end of the welcome text
  ClickNext := SetupMessage(msgClickNext);
  Text := WizardForm.WelcomeLabel2.Caption;
  P := Pos(ClickNext, Text);
  if P > 0 then WizardForm.WelcomeLabel2.Caption := TrimRight(Copy(Text, 1, P - 1));
  WizardForm.WelcomeLabel2.AdjustHeight;
  Top := WizardForm.WelcomeLabel2.Top + WizardForm.WelcomeLabel2.Height + ScaleY(16);
  Top := AddLinkLine('GitHub:', 'https://github.com/vivo1970/lps-basic', Top, @GitHubClick);
  Top := AddLinkLine('', 'info@andreavivoda.com', Top, @MailClick);
  Top := AddLinkLine('', 'www.andreavivoda.com', Top, @WebsiteClick);
  if P > 0 then
  begin
    Last := TNewStaticText.Create(WizardForm);
    Last.Parent := WizardForm.WelcomePage;
    Last.Left := WizardForm.WelcomeLabel2.Left;
    Last.Top := Top + ScaleY(10);
    Last.Caption := ClickNext;
  end;
end;
