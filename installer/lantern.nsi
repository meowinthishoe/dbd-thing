; Lantern setup. Installs for the current user only, adds no autostart and no background service. It never asks for
; administrator rights, except when Lantern is removed while it blocks regions: those lines are not the user's to delete. Built with: makensis -DVERSION=0.9.0 installer/lantern.nsi   (after dotnet publish into publish/)
!ifndef VERSION
  !error "VERSION is missing"
!endif
Unicode true
ManifestDPIAware true
RequestExecutionLevel user
SetCompressor /SOLID lzma
!include MUI2.nsh
!include x64.nsh
!include WinVer.nsh
!include FileFunc.nsh
!include LogicLib.nsh

!define FOLDER "$LOCALAPPDATA\Programs\Lantern"
!define UNINSTALL "Software\Microsoft\Windows\CurrentVersion\Uninstall\Lantern"

Name "Lantern ${VERSION}"
OutFile "..\dist\Lantern-Setup-${VERSION}.exe"
InstallDir "${FOLDER}"
BrandingText " "
VIProductVersion "${VERSION}.0"
VIAddVersionKey ProductName "Lantern"
VIAddVersionKey FileDescription "Lantern setup"
VIAddVersionKey FileVersion "${VERSION}"
VIAddVersionKey LegalCopyright ""

!define MUI_ICON "..\src\Lantern\lantern.ico"
!define MUI_UNICON "..\src\Lantern\lantern.ico"
!define MUI_ABORTWARNING
!define MUI_WELCOMEPAGE_TEXT "Lantern is installed for your Windows user only. It does not start with Windows and changes nothing in the game."
!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_COMPONENTS
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\Lantern.exe"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_COMPONENTS
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

; "/S /UPDATE" is what Lantern itself starts for an update: wait until it has closed, install, open it again
Var Updating
Var Waited

; A running program cannot be opened for writing
!macro NotRunning
  again:
  ${If} ${FileExists} "${FOLDER}\Lantern.exe"
    ClearErrors
    FileOpen $0 "${FOLDER}\Lantern.exe" a
    ${If} ${Errors}
      ${If} $Updating == 1
      ${AndIf} $Waited < 60
        IntOp $Waited $Waited + 1
        Sleep 500
        Goto again
      ${EndIf}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Please close Lantern first. It may be running as an icon next to the clock: right-click it, then Quit." /SD IDCANCEL IDRETRY again
      SetErrorLevel 2
      Quit
    ${EndIf}
    FileClose $0
  ${EndIf}
!macroend

Function .onInit
  ${IfNot} ${RunningX64}
  ${OrIfNot} ${AtLeastWin10}
    MessageBox MB_OK|MB_ICONSTOP "Lantern needs 64-bit Windows 10 or 11." /SD IDOK
    SetErrorLevel 3
    Quit
  ${EndIf}
  StrCpy $INSTDIR "${FOLDER}"
  StrCpy $Updating 0
  StrCpy $Waited 0
  ${GetParameters} $0
  ClearErrors
  ${GetOptions} $0 "/UPDATE" $1
  ${IfNot} ${Errors}
    StrCpy $Updating 1
  ${EndIf}
  !insertmacro NotRunning
FunctionEnd

Function .onInstSuccess
  ${If} $Updating == 1
    Exec '"${FOLDER}\Lantern.exe"'
  ${EndIf}
FunctionEnd

Function un.onInit
  !insertmacro NotRunning
FunctionEnd

; Without this the regions would stay blocked, with nothing left to allow them again
Function un.AllowRegions
  ClearErrors
  FileOpen $0 "$WINDIR\System32\drivers\etc\hosts" r
  ${If} ${Errors}
    Return
  ${EndIf}
  StrCpy $2 0
  ${Do}
    ClearErrors
    FileRead $0 $1
    ${If} ${Errors}
      ${ExitDo}
    ${EndIf}
    StrCpy $1 $1 13
    ${If} $1 == "# >>> Lantern"
      StrCpy $2 1
      ${ExitDo}
    ${EndIf}
  ${Loop}
  FileClose $0
  ${If} $2 == 1
  ${AndIf} ${FileExists} "${FOLDER}\Lantern.Servers.exe"
    allow:
    ClearErrors
    ExecShellWait "open" "${FOLDER}\Lantern.Servers.exe" "off"
    ${If} ${Errors}
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "Lantern still blocks regions of Dead by Daylight. Windows has to allow the change so that they are free again. With Cancel they stay blocked." /SD IDCANCEL IDRETRY allow
    ${EndIf}
  ${EndIf}
FunctionEnd

Section "Lantern"
  SectionIn RO
  RMDir /r "${FOLDER}"          ; files of an older version; settings and pictures are in another folder
  SetOutPath "${FOLDER}"
  File /r "..\publish\*.*"
  WriteUninstaller "${FOLDER}\Uninstall.exe"
  CreateShortcut "$SMPROGRAMS\Lantern.lnk" "${FOLDER}\Lantern.exe"
  WriteRegStr HKCU "${UNINSTALL}" DisplayName "Lantern"
  WriteRegStr HKCU "${UNINSTALL}" DisplayVersion "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL}" DisplayIcon "${FOLDER}\Lantern.exe"
  WriteRegStr HKCU "${UNINSTALL}" UninstallString '"${FOLDER}\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL}" QuietUninstallString '"${FOLDER}\Uninstall.exe" /S'
  WriteRegDWORD HKCU "${UNINSTALL}" NoModify 1
  WriteRegDWORD HKCU "${UNINSTALL}" NoRepair 1
SectionEnd

Section /o "Shortcut on the desktop"
  CreateShortcut "$DESKTOP\Lantern.lnk" "${FOLDER}\Lantern.exe"
SectionEnd

Section "un.Lantern"
  SectionIn RO
  Call un.AllowRegions
  RMDir /r "${FOLDER}"
  Delete "$SMPROGRAMS\Lantern.lnk"
  Delete "$DESKTOP\Lantern.lnk"
  DeleteRegValue HKCU "Software\Microsoft\Windows\CurrentVersion\Run" "Lantern"
  DeleteRegKey HKCU "${UNINSTALL}"
SectionEnd

Section /o "un.Settings, saved key and pictures"
  RMDir /r "$LOCALAPPDATA\Lantern"
SectionEnd
