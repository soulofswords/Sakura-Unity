#ifndef Edition
  #error Specify Edition as Companion or VTuber.
#endif
#if Edition == "Companion"
  #define OtherEdition "VTuber"
  #define EditionId "{{32FAB995-920F-4B4E-BF4D-D98015B91E14}"
  #define IconFile "companion.ico"
#elif Edition == "VTuber"
  #define OtherEdition "Companion"
  #define EditionId "{{81739DB2-8043-462A-92C7-7FF30B39B24F}"
  #define IconFile "vtuber.ico"
#else
  #error Unknown Sakura edition.
#endif
#define Product "Sakura " + Edition
#define Executable Product + ".exe"

#define Launcher Product + " Launcher.exe"
#define Compiler GetEnv("SystemRoot") + "\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
#define LaunchFile Payload + "\..\" + Launcher
#if Exec(Compiler, '/nologo /target:winexe /define:' + Edition + ' /win32icon:"' + Payload + '\Sakura\launcher\' + IconFile + '" /out:"' + LaunchFile + '" "' + SourcePath + '\SakuraLaunch.cs"', SourcePath, 1, SW_HIDE) != 0
  #error Failed to compile Sakura launcher
#endif
#define DataDir Product + "_Data"
#define InfoHash GetSHA256OfFile(Payload + "\" + DataDir + "\app.info")
#define BootHash GetSHA256OfFile(Payload + "\" + DataDir + "\boot.config")

[Setup]
AppId={#EditionId}
AppName={#Product}
AppVersion={#Version}
AppPublisher=Sakura
DefaultDirName={localappdata}\Programs\{#Product}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
UninstallDisplayIcon={app}\{#Executable}
SetupIconFile={#Payload}\Sakura\launcher\{#IconFile}
OutputBaseFilename=Sakura-{#Edition}-Setup-Windows-x64
WizardStyle=modern
#ifndef Comp
  #define Comp "lzma2/fast"
#endif
Compression={#Comp}
SolidCompression=yes

[InstallDelete]
; Clear the same removed runtime modules on an in-place update.
Type: files; Name: "{app}\Sakura\runtime\Lib\site-packages\PIL\_imagingmath.cp312-win_amd64.pyd"
Type: files; Name: "{app}\Sakura\runtime\Lib\site-packages\PIL\_imagingmath.pyi"
Type: files; Name: "{app}\Sakura\runtime\Lib\site-packages\PIL\ImageMath.py"
Type: files; Name: "{app}\Sakura\runtime\Lib\site-packages\PIL\__pycache__\ImageMath.cpython-312.pyc"

Type: files; Name: "{app}\Tools\SakuraTracking-venv\Lib\site-packages\PIL\_imagingmath.cp312-win_amd64.pyd"
Type: files; Name: "{app}\Tools\SakuraTracking-venv\Lib\site-packages\PIL\_imagingmath.pyi"
Type: files; Name: "{app}\Tools\SakuraTracking-venv\Lib\site-packages\PIL\ImageMath.py"
Type: files; Name: "{app}\Tools\SakuraTracking-venv\Lib\site-packages\PIL\__pycache__\ImageMath.cpython-312.pyc"

[Files]
Source: "{#LaunchFile}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#Payload}\*"; DestDir: "{app}"; Excludes: "\Sakura\settings.json,\Sakura\__pycache__\*"; Flags: ignoreversion recursesubdirs
Source: "{#Payload}\Sakura\settings.json"; DestDir: "{app}\Sakura"; Flags: onlyifdoesntexist uninsneveruninstall
Source: "..\Packages\com.vrmc.vrm\LICENSE.txt"; DestDir: "{app}\Licenses"; DestName: "UniVRM.txt"
Source: "..\Packages\com.vrmc.gltf\LICENSE.md"; DestDir: "{app}\Licenses"; DestName: "UniGLTF.md"
Source: "..\Packages\com.yohawing.mmd-loader\LICENSE"; DestDir: "{app}\Licenses"; DestName: "MMD Loader.txt"
Source: "..\Packages\com.webviewtoolkit.core\LICENSE"; DestDir: "{app}\Licenses"; DestName: "WebView Toolkit.txt"
Source: "..\Assets\Live2D\Cubism\LICENSE.md"; DestDir: "{app}\Licenses"; DestName: "Live2D Cubism.md"
Source: "..\Assets\Live2D\Cubism\Plugins\LICENSE.md"; DestDir: "{app}\Licenses"; DestName: "Live2D Cubism Core.md"

[Dirs]
Name: "{app}\Sakura\models\pmx"
Name: "{app}\Sakura\models\vrm"
Name: "{app}\Sakura\models\live2d"

[Tasks]
Name: "desktopicon"; Description: "Create a desktop shortcut"

[Icons]
Name: "{userprograms}\{#Product}"; Filename: "{app}\{#Launcher}"; WorkingDir: "{app}"; IconFilename: "{app}\{#Executable}"; Comment: "Open {#Product}"
Name: "{userdesktop}\{#Product}"; Filename: "{app}\{#Launcher}"; WorkingDir: "{app}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#Launcher}"; WorkingDir: "{app}"; Description: "Launch {#Product}"; Flags: nowait postinstall skipifsilent

[Code]
procedure CurStepChanged(CurStep: TSetupStep);
var
  DataDir: String;
begin
  if CurStep = ssPostInstall then begin
    DataDir := ExpandConstant('{app}\{#DataDir}\');
    if (CompareText(GetSHA256OfFile(DataDir + 'app.info'), '{#InfoHash}') <> 0) or
       (CompareText(GetSHA256OfFile(DataDir + 'boot.config'), '{#BootHash}') <> 0) then
      RaiseException('Unity startup files failed verification. Reinstall Sakura before starting it.');
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if FileExists(ExpandConstant('{app}\Sakura {#OtherEdition}.exe')) then
    Result := 'Choose a separate folder for {#Product}. This folder already contains Sakura {#OtherEdition}.';
end;
