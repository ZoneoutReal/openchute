Unicode true
Name "OpenChute ${VERSION}"
OutFile "${OUTPUT}"
InstallDir "$LOCALAPPDATA\Programs\OpenChute"
RequestExecutionLevel user
SetCompressor zlib
CRCCheck force
Icon "..\src\OpenChute\Assets\OpenChute.ico"
UninstallIcon "..\src\OpenChute\Assets\OpenChute.ico"
VIProductVersion "${VERSION}.0"
VIAddVersionKey "ProductName" "OpenChute"
VIAddVersionKey "FileDescription" "OpenChute Setup"
VIAddVersionKey "FileVersion" "${VERSION}"
VIAddVersionKey "ProductVersion" "${VERSION}"
VIAddVersionKey "LegalCopyright" "OpenChute contributors"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!define MUI_ABORTWARNING
!insertmacro MUI_PAGE_WELCOME
!define MUI_PAGE_HEADER_TEXT "Install OpenChute"
!define MUI_PAGE_HEADER_SUBTEXT "Install for your Windows account."
!insertmacro MUI_PAGE_INSTFILES
!define MUI_FINISHPAGE_RUN "$INSTDIR\versions\${VERSION}-${RID}\OpenChute.exe"
!define MUI_FINISHPAGE_RUN_TEXT "Start OpenChute"
!insertmacro MUI_PAGE_FINISH
!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_LANGUAGE "English"

!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\OpenChute"

Var finalPath
Var stagePath
Var previousPath

; The app owns this per-user directory. Disallow /D or registry-based changes
; to keep upgrades and uninstall scoped to this exact installation.
!macro AcquireInstallerMutex
  System::Call 'kernel32::CreateMutexW(p 0, i 0, w "Local\OpenChuteInstaller") p.r0 ?e'
  Pop $1
  ${If} $0 == 0
  ${OrIf} $1 == 183
    MessageBox MB_OK|MB_ICONSTOP "Another OpenChute setup is running." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
!macroend

Function .onInit
  SetShellVarContext current
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\OpenChute"
  !insertmacro AcquireInstallerMutex
  System::Call 'kernel32::IsWow64Process2(p -1, *i .r0, *i .r1) i.r2'
  IntOp $1 $1 & 0xffff
  ${If} $2 != 1
  ${OrIf} $1 != ${MACHINE}
    MessageBox MB_OK|MB_ICONSTOP "This installer is for ${RID}. Download the installer for your Windows architecture." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
FunctionEnd

!macro CheckAppClosed
  System::Call 'kernel32::OpenMutexW(i 0x100000, i 0, w "Local\OpenChute") p.r0'
  ${If} $0 != 0
    System::Call 'kernel32::CloseHandle(p r0)'
    MessageBox MB_OK|MB_ICONSTOP "Close OpenChute before continuing." /SD IDOK
    SetErrorLevel 1
    Abort
  ${EndIf}
!macroend

Section "OpenChute" Install
  !insertmacro CheckAppClosed
  StrCpy $stagePath "$INSTDIR\versions\.stage-${VERSION}-${RID}"
  StrCpy $finalPath "$INSTDIR\versions\${VERSION}-${RID}"
  ReadRegStr $previousPath HKCU "${UNINSTALL_KEY}" "CurrentVersionPath"

  ; An existing version is only reused if its complete payload was published.
  IfFileExists "$finalPath\installed.marker" 0 +3
  IfFileExists "$finalPath\OpenChute.exe" ready
  Goto failed
  IfFileExists "$finalPath\*.*" failed

  RMDir /r "$stagePath"
  ClearErrors
  SetOutPath "$stagePath"
  File /r "${SOURCE}\*"
  IfErrors failed
  IfFileExists "$stagePath\OpenChute.exe" +2
  Goto failed
  FileOpen $0 "$stagePath\installed.marker" w
  IfErrors failed
  FileWrite $0 "${VERSION}-${RID}"
  FileClose $0
  IfErrors failed

  ; The old application directory is left usable until extraction completes.
  SetOutPath "$INSTDIR"
  ClearErrors
  Rename "$stagePath" "$finalPath"
  IfErrors failed

  ready:
  SetOutPath "$finalPath"
  ClearErrors
  WriteUninstaller "$INSTDIR\Uninstall.exe"
  IfErrors failed
  CreateShortCut "$SMPROGRAMS\OpenChute.lnk" "$finalPath\OpenChute.exe"
  IfErrors failed

  ; Keep the last installed version accessible for recovery.
  StrCpy $0 "$INSTDIR\versions\"
  StrLen $1 $0
  StrCpy $2 $previousPath $1
  ${If} $2 == $0
  ${AndIf} $previousPath != $finalPath
    IfFileExists "$previousPath\installed.marker" 0 +3
    IfFileExists "$previousPath\OpenChute.exe" 0 +2
    CreateShortCut "$SMPROGRAMS\OpenChute (previous version).lnk" "$previousPath\OpenChute.exe"
  ${EndIf}

  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayName" "OpenChute"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayVersion" "${VERSION}"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "Publisher" "OpenChute contributors"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "CurrentVersionPath" "$finalPath"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "DisplayIcon" "$finalPath\OpenChute.exe"
  WriteRegStr HKCU "${UNINSTALL_KEY}" "UninstallString" '"$INSTDIR\Uninstall.exe"'
  WriteRegStr HKCU "${UNINSTALL_KEY}" "URLInfoAbout" "https://github.com/ZoneoutReal/openchute"
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKCU "${UNINSTALL_KEY}" "NoRepair" 1
  IfErrors failed
  Goto complete

  failed:
  SetOutPath "$INSTDIR"
  RMDir /r "$stagePath"
  MessageBox MB_OK|MB_ICONSTOP "OpenChute could not finish installing. Check available disk space and try again." /SD IDOK
  SetErrorLevel 1
  Abort
  complete:
SectionEnd

Function un.onInit
  SetShellVarContext current
  StrCpy $INSTDIR "$LOCALAPPDATA\Programs\OpenChute"
  !insertmacro AcquireInstallerMutex
FunctionEnd

Section "Uninstall"
  !insertmacro CheckAppClosed
  SetOutPath "$LOCALAPPDATA"
  ClearErrors
  RMDir /r "$INSTDIR\versions"
  IfErrors uninstallFailed
  Delete "$SMPROGRAMS\OpenChute.lnk"
  Delete "$SMPROGRAMS\OpenChute (previous version).lnk"
  DeleteRegKey HKCU "${UNINSTALL_KEY}"
  Delete "$INSTDIR\Uninstall.exe"
  RMDir "$INSTDIR"
  ; Local settings and downloaded voice model remain in LocalAppData\OpenChute.
  Goto uninstallComplete
  uninstallFailed:
  MessageBox MB_OK|MB_ICONSTOP "Close any running OpenChute processes and try uninstalling again." /SD IDOK
  SetErrorLevel 1
  Abort
  uninstallComplete:
SectionEnd
