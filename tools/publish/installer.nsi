Unicode true
RequestExecutionLevel admin
SetCompressor /SOLID lzma

!ifndef APP_STAGE
  !error "APP_STAGE must point to a clean self-contained publish folder."
!endif
!ifndef OUT_FILE
  !error "OUT_FILE must point to the installer output file."
!endif
!ifndef PRODUCT_VERSION
  !error "PRODUCT_VERSION is required."
!endif
!ifndef FILE_LIST
  !error "FILE_LIST must point to the generated runtime whitelist include."
!endif
!ifndef HELPER_FILE
  !error "HELPER_FILE must point to installer-process-check.ps1."
!endif
!ifndef APP_ICON
  !error "APP_ICON must point to the application icon."
!endif
!ifndef ESTIMATED_SIZE_KB
  !define ESTIMATED_SIZE_KB 0
!endif

!define PRODUCT_NAME "NetSpeedTest"
!define COMPANY_NAME "NetSpeedTest"
!define APP_EXE "NetSpeedTest.exe"
!define UNINSTALL_EXE "uninstall.exe"
!define UNINSTALL_KEY "Software\Microsoft\Windows\CurrentVersion\Uninstall\NetSpeedTest"
!define APP_KEY "Software\NetSpeedTest"
!define PROCESS_RUNNING 10
!define PROCESS_CHECK_FAILED 20

!define MUI_ICON "${APP_ICON}"
!define MUI_UNICON "${APP_ICON}"
!define MUI_ABORTWARNING
!define MUI_UNABORTWARNING
!define MUI_FINISHPAGE_NOAUTOCLOSE
!define MUI_UNFINISHPAGE_NOAUTOCLOSE

Name "${PRODUCT_NAME} ${PRODUCT_VERSION}"
Caption "${PRODUCT_NAME} 安装程序"
OutFile "${OUT_FILE}"
; A requireAdministrator app must live in a protected per-machine location.
InstallDir "$PROGRAMFILES64\NetSpeedTest"
InstallDirRegKey HKLM "${APP_KEY}" "InstallDir"
ShowInstDetails show
ShowUninstDetails show
BrandingText "${PRODUCT_NAME} ${PRODUCT_VERSION}"

VIProductVersion "${PRODUCT_VERSION}.0"
VIAddVersionKey "ProductName" "${PRODUCT_NAME}"
VIAddVersionKey "CompanyName" "${COMPANY_NAME}"
VIAddVersionKey "FileDescription" "NetSpeedTest 安装程序"
VIAddVersionKey "FileVersion" "${PRODUCT_VERSION}.0"
VIAddVersionKey "ProductVersion" "${PRODUCT_VERSION}"
VIAddVersionKey "LegalCopyright" "NetSpeedTest contributors"
VIAddVersionKey "OriginalFilename" "NetSpeedTest-${PRODUCT_VERSION}-Setup.exe"

!include "MUI2.nsh"
!include "LogicLib.nsh"
!include "${FILE_LIST}"

!define MUI_WELCOMEPAGE_TITLE "欢迎安装 ${PRODUCT_NAME}"
!define MUI_WELCOMEPAGE_TEXT "这是原版 NetSpeedTest ${PRODUCT_VERSION} 的 64 位安装程序。$\r$\n$\r$\n安装程序需要管理员权限，会把程序安装到这台电脑的受保护程序目录，并为这台电脑创建开始菜单和桌面快捷方式。$\r$\n$\r$\n安装只添加程序文件、快捷方式和卸载登记，不会改动或删除您已有的测速历史、设置和个人数据。$\r$\n$\r$\n点击“下一步”继续。"
!define MUI_DIRECTORYPAGE_TEXT_TOP "NetSpeedTest 将安装到下面的受保护程序目录。"
!define MUI_DIRECTORYPAGE_TEXT_DESTINATION "安装位置"
!define MUI_INSTFILESPAGE_COLORS "FFFFFF 000000"
!define MUI_FINISHPAGE_TITLE "${PRODUCT_NAME} 安装完成"
!define MUI_FINISHPAGE_TEXT "${PRODUCT_NAME} ${PRODUCT_VERSION} 已安装到您的电脑。$\r$\n$\r$\n已创建开始菜单和桌面快捷方式。以后可以从这些位置直接打开，也可以随时在 Windows 设置的应用列表里卸载。$\r$\n$\r$\n卸载程序默认保留测速历史、设置和其他个人数据，不会删除它们。"
!define MUI_FINISHPAGE_RUN "$INSTDIR\${APP_EXE}"
!define MUI_FINISHPAGE_RUN_TEXT "立即启动 NetSpeedTest（按原版规则申请管理员权限）"
!define MUI_FINISHPAGE_NOREBOOTSUPPORT

!insertmacro MUI_PAGE_WELCOME
!insertmacro MUI_PAGE_DIRECTORY
!insertmacro MUI_PAGE_INSTFILES
!insertmacro MUI_PAGE_FINISH

!insertmacro MUI_UNPAGE_CONFIRM
!insertmacro MUI_UNPAGE_INSTFILES
!insertmacro MUI_UNPAGE_FINISH

!insertmacro MUI_LANGUAGE "SimpChinese"

; Run the read-only process probe extracted from this installer/uninstaller.
; It returns 0 when no NetSpeedTest.exe runs from this install directory,
; 10 when one does, and 20 when the check itself could not complete.
!macro PROBE_TARGET_PROCESS PREFIX
  InitPluginsDir
  File /oname=$PLUGINSDIR\nst-process-check.ps1 "${HELPER_FILE}"
  StrCpy $R8 "retry_process"
  ${PREFIX}retry_process:
    nsExec::ExecToStack '"$SYSDIR\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "$PLUGINSDIR\nst-process-check.ps1" -InstallDir "$INSTDIR"'
    Pop $R8
    Pop $R9
    ${If} $R8 == "0"
      Goto ${PREFIX}process_clear
    ${EndIf}
    IfSilent ${PREFIX}silent_block
    ${If} $R8 == "${PROCESS_RUNNING}"
      MessageBox MB_RETRYCANCEL|MB_ICONEXCLAMATION "检测到 NetSpeedTest 正在从安装目录运行。$\r$\n$\r$\n右键点击任务栏通知区域（屏幕右下角）里的 NetSpeedTest 图标，选择“退出”，等它完全关闭后，再点击“重试”。$\r$\n$\r$\n本次操作尚未改动任何程序文件、快捷方式或卸载登记。" IDRETRY ${PREFIX}retry_process IDCANCEL ${PREFIX}cancelled
      Goto ${PREFIX}cancelled
    ${EndIf}
    MessageBox MB_RETRYCANCEL|MB_ICONSTOP "暂时无法确认 NetSpeedTest 是否正在运行。$\r$\n$\r$\n请先从屏幕右下角托盘里退出 NetSpeedTest，然后再点击“重试”。如果仍然无法继续，请重启电脑后再操作。$\r$\n$\r$\n本次操作尚未改动任何程序文件、快捷方式或卸载登记。" IDRETRY ${PREFIX}retry_process IDCANCEL ${PREFIX}cancelled
    Goto ${PREFIX}cancelled
  ${PREFIX}silent_block:
    ${If} $R8 == "${PROCESS_RUNNING}"
      SetErrorLevel ${PROCESS_RUNNING}
    ${Else}
      SetErrorLevel ${PROCESS_CHECK_FAILED}
    ${EndIf}
    Quit
  ${PREFIX}cancelled:
    SetErrorLevel 11
    Quit
  ${PREFIX}process_clear:
    Nop
!macroend

Function .onInit
  SetRegView 64
  SetShellVarContext all
  !insertmacro PROBE_TARGET_PROCESS ""
FunctionEnd

Function un.onInit
  SetRegView 64
  SetShellVarContext all
  !insertmacro PROBE_TARGET_PROCESS "un_"
FunctionEnd

Section "${PRODUCT_NAME}" SecMain
  SectionIn RO
  SetRegView 64
  SetShellVarContext all

  ; APP_STAGE is a fresh unique publish folder verified by build-installer.ps1.
  ; Belt-and-braces runtime guards: never package generated data or logs.
  IfFileExists "${APP_STAGE}\data\*.*" 0 no_data_guard
  MessageBox MB_ICONSTOP|MB_OK "安装源中包含不应打包的用户数据，安装已停止。"
  Abort
no_data_guard:
  IfFileExists "${APP_STAGE}\.portable-data" 0 no_marker_guard
  MessageBox MB_ICONSTOP|MB_OK "安装源中包含不应打包的便携数据标记，安装已停止。"
  Abort
no_marker_guard:

  SetOutPath "$INSTDIR"
  SetOverwrite on
  ; This generated list is the complete runtime-file whitelist fixed at build time.
  !insertmacro NST_INSTALL_FILES
  WriteUninstaller "$INSTDIR\${UNINSTALL_EXE}"

  CreateDirectory "$SMPROGRAMS\NetSpeedTest"
  CreateShortCut "$SMPROGRAMS\NetSpeedTest\NetSpeedTest.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0 SW_SHOWNORMAL "" "NetSpeedTest 网络测速"
  CreateShortCut "$SMPROGRAMS\NetSpeedTest\卸载 NetSpeedTest.lnk" "$INSTDIR\${UNINSTALL_EXE}" "" "$INSTDIR\${UNINSTALL_EXE}" 0
  CreateShortCut "$DESKTOP\NetSpeedTest.lnk" "$INSTDIR\${APP_EXE}" "" "$INSTDIR\${APP_EXE}" 0 SW_SHOWNORMAL "" "NetSpeedTest 网络测速"

  WriteRegStr HKLM "${APP_KEY}" "InstallDir" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayName" "${PRODUCT_NAME}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayVersion" "${PRODUCT_VERSION}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "Publisher" "${COMPANY_NAME}"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "DisplayIcon" "$INSTDIR\${APP_EXE},0"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "InstallLocation" "$INSTDIR"
  WriteRegStr HKLM "${UNINSTALL_KEY}" "UninstallString" "$\"$INSTDIR\${UNINSTALL_EXE}$\""
  WriteRegStr HKLM "${UNINSTALL_KEY}" "QuietUninstallString" "$\"$INSTDIR\${UNINSTALL_EXE}$\" /S"
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoModify" 1
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "NoRepair" 1
  WriteRegDWORD HKLM "${UNINSTALL_KEY}" "EstimatedSize" ${ESTIMATED_SIZE_KB}
SectionEnd

Section "Uninstall"
  SetRegView 64
  SetShellVarContext all

  ; Deliberately no RMDir /r here. Delete only the build-time runtime whitelist,
  ; then remove only empty directories. data\, .portable-data and every other
  ; user-owned file are not in the whitelist and therefore remain untouched.
  !insertmacro NST_DELETE_FILES
  Delete "$DESKTOP\NetSpeedTest.lnk"
  Delete "$SMPROGRAMS\NetSpeedTest\NetSpeedTest.lnk"
  Delete "$SMPROGRAMS\NetSpeedTest\卸载 NetSpeedTest.lnk"
  RMDir "$SMPROGRAMS\NetSpeedTest"
  DeleteRegKey HKLM "${UNINSTALL_KEY}"
  DeleteRegKey HKLM "${APP_KEY}"
  ; Non-recursive: succeeds only if the directory is empty.
  RMDir "$INSTDIR"
SectionEnd
