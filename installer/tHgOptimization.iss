; Instalador do tHg Optimization (Inno Setup 6), no estilo dos apps conhecidos: uma tela com o botão INSTALAR,
; barra de progresso e o app abre sozinho no fim. Gerado pelo GitHub Actions (publicar.yml), por publicar.bat ou
; por GERAR-INSTALADOR.bat. Compilar à mão: iscc installer\tHgOptimization.iss [/DAppVersion=x.y.z] /DSourceExe=..\dist\tHgOptimization.exe
; Imagens do assistente: docs/gerar-imagens-instalador.py

#ifdef SourceDir
  #ifndef AppVersion
    #define VerMajor 0
    #define VerMinor 0
    #define VerRev 0
    #define VerBuild 0
    #expr GetVersionComponents(AddBackslash(SourcePath) + SourceDir + "\tHgOptimization.exe", VerMajor, VerMinor, VerRev, VerBuild)
    #define AppVersion Str(VerMajor) + "." + Str(VerMinor) + "." + Str(VerRev)
  #endif
#else
  #ifndef SourceExe
    #define SourceExe "..\dist\tHgOptimization.exe"
  #endif
  ; Sem /DAppVersion, a versão vem do próprio .exe (definida em Directory.Build.props): nunca há número fixo aqui.
  #ifndef AppVersion
    #define VerMajor 0
    #define VerMinor 0
    #define VerRev 0
    #define VerBuild 0
    #expr GetVersionComponents(AddBackslash(SourcePath) + SourceExe, VerMajor, VerMinor, VerRev, VerBuild)
    #define AppVersion Str(VerMajor) + "." + Str(VerMinor) + "." + Str(VerRev)
  #endif
#endif

[Setup]
AppId={{6F2C1E9A-7B4D-4C1E-9E3A-0D5B7A1C9E42}
; Sem AppMutex: o Inno confere o mutex logo ao abrir e, em /VERYSILENT /SUPPRESSMSGBOXES, CANCELA calado se o app ainda
; estiver fechando (foi o que travou toda atualização para a 2.3 e a 2.4). A espera pelo app fica no InitializeSetup abaixo.
AppName=tHg Optimization
AppVersion={#AppVersion}
AppVerName=tHg Optimization {#AppVersion}
AppPublisher=tHg
AppCopyright=tHg · baseado no RESET EXPLODE (MIT)
VersionInfoVersion={#AppVersion}
VersionInfoDescription=Instalador do tHg Optimization
DefaultDirName={autopf}\tHg Optimization
DefaultGroupName=tHg Optimization
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.17763
OutputDir=..\dist
OutputBaseFilename=tHgOptimization-Setup-{#AppVersion}
SetupIconFile=..\Assets\app.ico
UninstallDisplayIcon={app}\tHgOptimization.exe
UninstallDisplayName=tHg Optimization
WizardStyle=modern
WizardImageFile=wizard-1x.bmp,wizard-2x.bmp
WizardSmallImageFile=wizard-small-1x.bmp,wizard-small-2x.bmp
WizardImageStretch=no
Compression=lzma2/ultra64
SolidCompression=yes
CloseApplications=yes
RestartApplications=no
; Um clique: sem escolher pasta, sem menu Iniciar separado, sem tela de revisão e sem tela final.
DisableWelcomePage=no
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableReadyPage=yes
DisableFinishedPage=yes
ShowLanguageDialog=no

[Languages]
Name: "ptbr"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Messages]
ptbr.WelcomeLabel1=tHg Optimization
ptbr.WelcomeLabel2=Desempenho, segurança e diagnóstico para o seu PC gamer.%n%nRequer Windows 10 build 17763 (1809) ou superior, ou Windows 11, 64 bits.%n%nO instalador vai:%n  • instalar o tHg Optimization {#AppVersion}%n  • criar atalhos na Área de Trabalho e no Menu Iniciar%n  • registrar o agente ThgAgent como administrador (roda na sessão de quem fizer logon e fica ativo depois de fechar o app)%n  • tentar instalar o driver PawnIO pelo winget, se estiver disponível e não for atualização; sem winget ou internet, instale depois pelo comando indicado no app%n%nA instalação não aplica ajustes de desempenho ou segurança no Windows: eles só rodam quando você escolher dentro do app, que abre com os privilégios de quem o iniciou.%n%nO que volta e o que não volta: antes de desinstalar, a Central de Restauração (Otimizar › Restaurar) devolve os ajustes que têm valor original guardado. Arquivos e caches apagados pela Limpeza e o driver removido pelo DDU (reinstale pelo backup ou pelo instalador do fabricante) não voltam por ela. Desinstalar o tHg remove o app, o agente e os atalhos, mas não desfaz os ajustes nem apaga as configurações e cópias em %ProgramData%\tHgOptimization. Leva menos de um minuto.
ptbr.SetupWindowTitle=Instalar tHg Optimization
ptbr.ConfirmUninstall=Remover %1? O app, o agente e os atalhos serão removidos, mas os ajustes aplicados no Windows não são desfeitos e as configurações e cópias em %ProgramData%\tHgOptimization ficam. Para voltar os ajustes, cancele e use a Central de Restauração (Otimizar › Restaurar) antes de desinstalar.
ptbr.StatusExtractFiles=Copiando o tHg Optimization…

[Files]
#ifdef SourceDir
Source: "{#SourceDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
#else
Source: "{#SourceExe}"; DestDir: "{app}"; Flags: ignoreversion
#endif
Source: "..\LEIA-ME.txt"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\tHg Optimization"; Filename: "{app}\tHgOptimization.exe"
Name: "{autodesktop}\tHg Optimization"; Filename: "{app}\tHgOptimization.exe"

[Run]
; PawnIO pelo winget (oficial, assinado). Sem winget ou sem internet, o app mostra o botão CORRIGIR depois.
; runasoriginaluser: o winget.exe fica em %LocalAppData%, onde o usuário escreve. Rodá-lo como administrador daria admin a
; qualquer programa que trocasse esse arquivo; sem elevação, quem pede o UAC é o instalador do PawnIO (assinado).
Filename: "{code:WingetPath}"; Parameters: "install --id namazso.PawnIO --source winget -e --silent --accept-package-agreements --accept-source-agreements"; \
  StatusMsg: "Instalando o driver de sensores (PawnIO)…"; Flags: runhidden waituntilterminated runasoriginaluser; Check: HasWinget and not IsUpdate
; Registra o daemon Rust (ThgAgent.exe) numa Tarefa Agendada (sem pop-up UAC no uso diário). Principal: o grupo Usuários,
; para rodar na sessão de quem fizer logon (e não só na conta que digitou a senha de administrador no UAC); nível mais alto
; disponível; roda na bateria e sem o limite padrão de 72 h. Se o PowerShell falhar, o comando antigo do schtasks fica de reserva.
Filename: "{sys}\WindowsPowerShell\v1.0\powershell.exe"; Parameters: "{code:AgentTaskParams}"; \
  StatusMsg: "Registrando o agente…"; Flags: runhidden waituntilterminated; Check: HasAgent
Filename: "{sys}\schtasks.exe"; Parameters: "/Create /TN ""tHg Optimization Agent"" /TR ""\""{app}\ThgAgent.exe\"""" /SC ONLOGON /RL HIGHEST /F"; \
  Flags: runhidden waituntilterminated; Check: HasAgent and AgentTaskMissing
Filename: "{sys}\schtasks.exe"; Parameters: "/Run /TN ""tHg Optimization Agent"""; \
  Flags: runhidden nowait; Check: HasAgent
; Abre o app sem elevação no fim, como os instaladores conhecidos (não em instalação silenciosa /SILENT).
Filename: "{app}\tHgOptimization.exe"; Flags: nowait skipifsilent shellexec runasoriginaluser
; Atualização pelo próprio app (/VERYSILENT /UPDATE): abre a versão nova sozinho, na bandeja se estava na bandeja.
Filename: "{app}\tHgOptimization.exe"; Parameters: "--after-update"; Flags: nowait runasoriginaluser; Check: IsUpdate

[UninstallRun]
Filename: "{sys}\taskkill.exe"; Parameters: "/F /IM ThgAgent.exe"; Flags: runhidden; RunOnceId: "KillAgent"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""tHg Optimization Agent"" /F"; Flags: runhidden; RunOnceId: "DelAgentTask"
Filename: "{sys}\schtasks.exe"; Parameters: "/Delete /TN ""tHg Optimization"" /F"; Flags: runhidden; RunOnceId: "DelStartupTask"

; As configurações e as cópias em %ProgramData%\tHgOptimization ficam ao desinstalar: guardam os valores originais
; dos ajustes do Windows. A desinstalação não desfaz ajustes; para desfazer, use a Central de Restauração ANTES.

[Code]
function WingetPath(Param: String): String;
begin
  Result := ExpandConstant('{localappdata}\Microsoft\WindowsApps\winget.exe');
end;

function IsUpdate: Boolean;
begin
  Result := WizardSilent and (Pos('/UPDATE', Uppercase(GetCmdTail)) > 0);
end;

function HasAgent: Boolean;
begin
  Result := FileExists(ExpandConstant('{app}\ThgAgent.exe'));
end;

function AgentTaskParams(Param: String): String;
var
  Exe: String;
begin
  Exe := ExpandConstant('{app}\ThgAgent.exe');
  StringChangeEx(Exe, '''', '''''', True);
  Result := '-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command "' +
    '$a = New-ScheduledTaskAction -Execute ''' + Exe + '''; ' +
    '$t = New-ScheduledTaskTrigger -AtLogOn; ' +
    '$p = New-ScheduledTaskPrincipal -GroupId ''S-1-5-32-545'' -RunLevel Highest; ' +
    '$s = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -MultipleInstances IgnoreNew; ' +
    'Register-ScheduledTask -TaskName ''tHg Optimization Agent'' -Action $a -Trigger $t -Principal $p -Settings $s -Force | Out-Null"';
end;

function AgentTaskMissing: Boolean;
var
  Code: Integer;
begin
  Result := not (Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "tHg Optimization Agent"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0));
  if Result then Log('A tarefa do agente não foi criada pelo PowerShell: usando o schtasks.');
end;

{ O ThgAgent.exe da tarefa agendada não atende pedido de fechar: sem encerrá-lo antes, o arquivo fica travado e a cópia falha.
  Ele volta logo depois, pelo /Run da tarefa. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Code: Integer;
begin
  Result := '';
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/F /IM ThgAgent.exe', '', SW_HIDE, ewWaitUntilTerminated, Code);
end;

const
  SingleMutex = 'Local\ThgOptimization.SingleInstance';

{ Atualização pelo app: o tHg ainda está fechando quando o instalador abre. Espera até 45 s ele sair; se ainda estiver aberto,
  segue e o Restart Manager (/CLOSEAPPLICATIONS) fecha o processo. O ThgAgent não entra na espera: o da tarefa agendada
  continua vivo de propósito depois que a UI fecha, e o PrepareToInstall o encerra antes da cópia.
  Instalação à mão com o app aberto: pede para fechar, como os instaladores conhecidos. }
function WaitAppClosed(Secs: Integer): Boolean;
var
  I: Integer;
begin
  I := 0;
  while CheckForMutexes(SingleMutex) and (I < Secs * 4) do
  begin
    Sleep(250);
    I := I + 1;
  end;
  Result := not CheckForMutexes(SingleMutex);
  if Result then Sleep(500);
end;

function AskCloseApp: Boolean;
begin
  Result := True;
  while CheckForMutexes(SingleMutex) do
    if SuppressibleMsgBox('O tHg Optimization está aberto. Feche o app (inclusive o ícone na bandeja, perto do relógio) e clique em Repetir.',
         mbError, MB_RETRYCANCEL, IDCANCEL) <> IDRETRY then
    begin
      Result := False;
      Exit;
    end;
end;

function InitializeSetup: Boolean;
begin
  if IsUpdate then
  begin
    if not WaitAppClosed(45) then Log('O tHg continuou aberto depois de 45 s: o Restart Manager vai fechá-lo.');
    Result := True;
  end
  else
    Result := AskCloseApp;
end;

function InitializeUninstall: Boolean;
begin
  Result := AskCloseApp;
end;

function HasWinget: Boolean;
begin
  Result := FileExists(WingetPath(''));
end;

function StartupRunAddParams: String;
var
  Exe: String;
begin
  Exe := ExpandConstant('{app}\tHgOptimization.exe');
  Result := 'add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "tHg Optimization" /t REG_SZ /d "\"' + Exe + '\" --tray" /f';
end;

{ "Iniciar com o Windows" era uma tarefa agendada criada por uma versão antiga. Se ela existir, o usuário já tinha a opção
  ligada: apaga a tarefa e grava o valor Run do usuário original com o --tray, sem administrador no uso diário. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Code: Integer;
begin
  if CurStep <> ssPostInstall then Exit;
  if not (Exec(ExpandConstant('{sys}\schtasks.exe'), '/Query /TN "tHg Optimization"', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0)) then Exit;
  if not (Exec(ExpandConstant('{sys}\schtasks.exe'), '/Delete /TN "tHg Optimization" /F', '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0)) then
  begin
    Log('Não foi possível apagar a tarefa antiga "tHg Optimization"; mantendo para não perder a inicialização.');
    Exit;
  end;
  if not (ExecAsOriginalUser(ExpandConstant('{sys}\reg.exe'), StartupRunAddParams, '', SW_HIDE, ewWaitUntilTerminated, Code) and (Code = 0)) then
    Log('Não foi possível gravar o valor Run "tHg Optimization" do usuário original.');
end;

{ O Inno Setup 6 não permite ExecAsOriginalUser na desinstalação. O desinstalador roda elevado, então apagamos o valor Run
  "tHg Optimization" das colmeias de usuário carregadas em HKEY_USERS: isso alcança o usuário original mesmo quando o UAC
  elevou com outra conta administrativa. }
procedure DeleteStartupRunValue;
var
  Users: TArrayOfString;
  I: Integer;
  SubKey: String;
begin
  if not RegGetSubkeyNames(HKEY_USERS, '', Users) then
  begin
    Log('Não foi possível listar os usuários para apagar o valor Run "tHg Optimization".');
    Exit;
  end;
  for I := 0 to GetArrayLength(Users) - 1 do
  begin
    SubKey := Users[I] + '\Software\Microsoft\Windows\CurrentVersion\Run';
    if RegValueExists(HKEY_USERS, SubKey, 'tHg Optimization') then
      if not RegDeleteValue(HKEY_USERS, SubKey, 'tHg Optimization') then
        Log('Não foi possível apagar o valor Run "tHg Optimization" de ' + Users[I] + '.');
  end;
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
begin
  if CurUninstallStep = usUninstall then
    DeleteStartupRunValue;
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  { Na tela de boas-vindas o botão vira INSTALAR: é a única tela antes do progresso. }
  if CurPageID = wpWelcome then
    WizardForm.NextButton.Caption := 'Instalar';
end;
