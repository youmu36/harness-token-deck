Unicode True
RequestExecutionLevel user
ManifestDPIAware true
Name "Harness Token Deck ${APPVERSION}"
VIProductVersion "${FILEVERSION}"
VIAddVersionKey "ProductName" "Harness Token Deck"
VIAddVersionKey "FileDescription" "Harness Token Deck ${APPVERSION} Setup"
VIAddVersionKey "LegalCopyright" "Copyright 2026 Harness Token Deck contributors"
VIAddVersionKey "ProductVersion" "${APPVERSION}"
VIAddVersionKey "FileVersion" "${FILEVERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\HarnessDeck.Local.V2"
SetCompressor /SOLID lzma
!include "MUI2.nsh"
!include "FileFunc.nsh"
!include "LogicLib.nsh"
!define MUI_ICON "..\..\src\Desktop\Deck.ico"
!define MUI_UNICON "..\..\src\Desktop\Deck.ico"
!define ENTRY "Software\Microsoft\Windows\CurrentVersion\Uninstall\HarnessDeck.Local.V2"
!define MUI_ABORTWARNING
!define MUI_COMPONENTSPAGE_NODESC
!define MUI_WELCOMEPAGE_TEXT "将为当前用户安装 Harness Token Deck ${APPVERSION}。$\r$\n$\r$\n从 0.6.0、旧试用版或 Python 版切换时请先备份并选择新目录。新版从独立账本开始，不自动迁移旧账。桌面已有同名快捷方式时，请取消创建快捷方式。$\r$\n$\r$\n当前代版本重装或升级时，请从托盘退出程序，选择原安装目录。"
!insertmacro MUI_PAGE_WELCOME
!define MUI_DIRECTORYPAGE_TEXT_TOP "选择空目录或本代应用的原安装目录。安装到原目录时将覆盖升级，保留账本和设置。"
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Harness Token Deck.exe"
!define MUI_FINISHPAGE_RUN_NOTCHECKED
!insertmacro MUI_PAGE_FINISH
!define MUI_UNCONFIRMPAGE_TEXT_TOP "卸载 Harness Token Deck 前，请先从托盘退出。默认保留数据。可选择删除当前账本、设置、授权文件和界面缓存。独立数据目录、旧版数据、OneDrive 云文件和备份将保留。"
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "SimpChinese"

Var RemoveData
Var Isolated
Var Original
Var Shortcut
!macro ParseMode
  StrCpy $Isolated ""
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/ISOLATED" $1
  ${IfNot} ${Errors}
    StrCpy $Isolated "-Isolated"
  ${EndIf}
  ClearErrors
!macroend

Section "Harness Token Deck 主程序" Core
  SectionIn RO
  AddSize ${KBYTES}
SectionEnd
Section "创建桌面快捷方式" Link
SectionEnd
Section "-Install"
  ${If} $Original != ""
  ${AndIf} $Original != $INSTDIR
    MessageBox MB_OK|MB_ICONSTOP "已安装在 $Original 。如需更换目录，请先卸载旧程序。" /SD IDOK
    SetErrorLevel 2
    Abort
  ${EndIf}
  IfFileExists "$INSTDIR\HarnessDeck.exe" upgrade
  IfFileExists "$INSTDIR\Harness Token Deck.exe" 0 install
upgrade:
  StrCpy $2 "覆盖安装"
  StrCpy $3 "旧版"
  IfFileExists "$INSTDIR\app\build.txt" 0 checkRegistry
  FileOpen $0 "$INSTDIR\app\build.txt" r
  FileRead $0 $3 16
  FileClose $0
  Goto compareBuild
checkRegistry:
  ${If} $Original == $INSTDIR
    ReadRegStr $3 HKCU "${ENTRY}" "DisplayVersion"
  ${EndIf}
compareBuild:
  StrLen $0 $3
  ${If} $0 == 15
    System::Call 'kernel32::lstrcmpW(w r3,w "${BUILD}") i .r0'
    ${If} $0 > 0
      MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "已安装版本 $3 比本版 ${BUILD} 新。旧程序可能无法打开新版账本。确认已备份并继续降级？" /SD IDNO IDYES install
      SetErrorLevel 2
      Abort
    ${ElseIf} $0 == 0
      StrCpy $2 "重新安装"
    ${Else}
      StrCpy $2 "升级"
    ${EndIf}
  ${EndIf}
  MessageBox MB_YESNO|MB_ICONQUESTION "确认$2 Harness Token Deck？$\r$\n$3 → ${BUILD}$\r$\n$INSTDIR$\r$\n将替换程序组件并移除旧清单内的过期文件，保留账本和个人设置。" /SD IDYES IDYES install
  SetErrorLevel 2
  Abort
install:
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  File "${HELPERS}\install.ps1"
  File "${HELPERS}\Files.ps1"
  SetOutPath "$PLUGINSDIR\payload"
  File /r "${PAYLOAD}\*"
  WriteUninstaller "$PLUGINSDIR\payload\Uninstall.exe"
  SectionGetFlags ${Link} $Shortcut
  IntOp $Shortcut $Shortcut & ${SF_SELECTED}
  DetailPrint "正在安装到 $INSTDIR"
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -NonInteractive -WindowStyle Hidden -File "$PLUGINSDIR\install.ps1" -Destination "$INSTDIR" -DesktopLink $Shortcut $Isolated'
  Pop $0
  Pop $1
  ${If} $0 != 0
    DetailPrint "$1"
    MessageBox MB_ICONSTOP|MB_OK "安装失败。请从托盘退出程序，确认目录可写且为空或含本程序安装清单，并检查桌面是否有同名快捷方式。详见安装日志。" /SD IDOK
    SetErrorLevel 3
    Abort
  ${EndIf}
  ${If} $Isolated == ""
    WriteRegStr HKCU "${ENTRY}" "DisplayName" "Harness Token Deck"
    WriteRegStr HKCU "${ENTRY}" "DisplayVersion" "${APPVERSION}"
    WriteRegStr HKCU "${ENTRY}" "InstallLocation" "$INSTDIR"
    WriteRegStr HKCU "${ENTRY}" "DisplayIcon" "$INSTDIR\Harness Token Deck.exe"
    WriteRegStr HKCU "${ENTRY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
    WriteRegDWORD HKCU "${ENTRY}" "NoModify" 1
    WriteRegDWORD HKCU "${ENTRY}" "NoRepair" 1
    WriteRegDWORD HKCU "${ENTRY}" "DesktopLink" $Shortcut
  ${EndIf}
  SetOutPath "$INSTDIR"
SectionEnd

Function .onInit
  !insertmacro ParseMode
  ${If} $Isolated == ""
    ReadRegStr $Original HKCU "${ENTRY}" "InstallLocation"
    ${If} $Original == ""
    ${AndIf} ${FileExists} "$DESKTOP\Harness Token Deck.lnk"
      !insertmacro UnselectSection ${Link}
    ${EndIf}
    ${If} $Original != ""
    ${AndIf} ${FileExists} "$Original\app\installed.txt"
      StrCpy $INSTDIR $Original
      ReadRegDWORD $1 HKCU "${ENTRY}" "DesktopLink"
      ${If} $1 == 0
        !insertmacro UnselectSection ${Link}
      ${EndIf}
    ${Else}
      StrCpy $Original ""
    ${EndIf}
  ${EndIf}
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/NODESKTOP" $1
  ${IfNot} ${Errors}
    !insertmacro UnselectSection ${Link}
  ${EndIf}
  ClearErrors
FunctionEnd

Section "Uninstall"
  !insertmacro ParseMode
  InitPluginsDir
  SetOutPath "$PLUGINSDIR"
  StrCpy $RemoveData ""
  ${If} $Isolated == ""
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/KEEPDATA" $1
    IfErrors 0 keep
    MessageBox MB_YESNO|MB_ICONEXCLAMATION|MB_DEFBUTTON2 "是否删除应用数据？$\r$\n将永久删除当前账本、设置、授权文件和界面缓存，包括迁移到其他位置的当前数据库。备份、独立目录、旧版数据及云文件均保留。$\r$\n选择“否”可保留数据。" /SD IDNO IDNO keep
    StrCpy $RemoveData "-RemoveDatabase"
  ${Else}
    ${GetParameters} $0
    ClearErrors
    ${GetOptions} $0 "/REMOVEDATABASE" $1
    ${IfNot} ${Errors}
      StrCpy $RemoveData "-RemoveDatabase"
    ${EndIf}
  ${EndIf}
keep:
  File "${HELPERS}\uninstall.ps1"
  File "${HELPERS}\Files.ps1"
  nsExec::ExecToStack '"$WINDIR\Sysnative\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -NonInteractive -WindowStyle Hidden -File "$PLUGINSDIR\uninstall.ps1" -Destination "$INSTDIR" $Isolated $RemoveData'
  Pop $0
  Pop $1
  ${If} $0 != 0
    DetailPrint "$1"
    MessageBox MB_ICONSTOP|MB_OK "卸载未完成。请确认已从托盘退出，文件未被占用且安装清单有效。" /SD IDOK
    SetErrorLevel 4
    Abort
  ${EndIf}
  ${If} $Isolated == ""
    ReadRegStr $Original HKCU "${ENTRY}" "InstallLocation"
    ${If} $Original == $INSTDIR
      DeleteRegKey HKCU "${ENTRY}"
    ${EndIf}
  ${EndIf}
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
SectionEnd
