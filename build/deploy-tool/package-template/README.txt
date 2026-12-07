Task Planner v@@VERSION@@: install package
==========================================

For each person
---------------
1. Extract this whole ZIP into one folder.
2. Double-click Install-TaskPlanner.cmd. Do not use "Run as administrator".
3. Task Planner installs for you only and opens. Sign in with your work account if Windows asks.
   There is nothing to type: the app registration IDs are already filled in.
4. Task Planner starts in Preview: it plans but writes nothing to Outlook until you run the write
   test in Settings and switch booking on yourself.

To uninstall
------------
Double-click Uninstall-TaskPlanner.cmd (not as administrator). Your tasks and settings are kept, so a
later install picks them up; to delete them too, run from a Command Prompt in this folder:
  Uninstall-TaskPlanner.cmd -RemoveData
Appointments Task Planner already booked stay in Outlook. To remove the future ones, use Settings >
"Remove future Task Planner events" in the app BEFORE uninstalling.

For IT (Intune or another deployment tool)
------------------------------------------
- Install command:  powershell.exe -NoProfile -ExecutionPolicy Bypass -File Install-TaskPlanner.ps1 -Quiet
- Install behavior: User (Task Planner installs per user, under %LOCALAPPDATA%; the script refuses to
  run as SYSTEM or as administrator).
- Detection: registry HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\TaskPlanner,
  value DisplayVersion = @@VERSION@@ (or the file %LOCALAPPDATA%\Programs\TaskPlanner\TaskPlanner.exe).
- Uninstall command:  powershell.exe -NoProfile -ExecutionPolicy Bypass -File Uninstall-TaskPlanner.ps1 -Quiet
  (add -RemoveData to delete the user's data too). Uninstall exit codes: 0 done or not installed;
  5 administrator/SYSTEM; 8 Task Planner did not exit; 9 files in use (entry kept; restart and rerun).
  Interactive alternative: "%LOCALAPPDATA%\Programs\TaskPlanner\TaskPlanner.exe" --uninstall
- Exit codes: 0 done; 5 cannot run here (administrator/SYSTEM, installer missing or hash wrong);
  6 existing settings unreadable or from a newer version (left unchanged); 7 already set up for a
  different app registration (left unchanged); 8 install or update failed.
- Log: %LOCALAPPDATA%\TaskPlanner\deploy-install.log (no names, addresses or full IDs).
- Check a copy without installing: Install-TaskPlanner.ps1 -CheckOnly
- If policy blocks unsigned scripts, sign Install-TaskPlanner.ps1 with the organization's code-signing
  certificate (the installer exe is unsigned too; see the specification, section 14).

Before anyone else can sign in, the Entra app registration must allow them: see
DEPLOYMENT-TENANT-STEPS.txt in the deployment tool (users or a group assigned to the enterprise app).

Installer SHA-256: @@SHA256@@
Tenant ID ends in @@TENANT_TAIL@@, client ID ends in @@CLIENT_TAIL@@. These are identifiers, not
secrets; the package holds no secret, token, account, task, setting or log of anyone.
Packaged on @@PACKAGED_ON@@ from Task Planner v@@VERSION@@.

Code written by an AI model (Claude, Anthropic) under the owner's direction.
