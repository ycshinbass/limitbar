Option Explicit
Dim shell, root, fso, command
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")
root = fso.GetParentFolderName(WScript.ScriptFullName)
command = "powershell.exe -NoProfile -STA -WindowStyle Hidden -File " & Chr(34) & root & "\LimitBar.ps1" & Chr(34)
On Error Resume Next
shell.Run command, 0, False
If Err.Number <> 0 Then
    MsgBox "LimitBar could not start. Read the included guide. Windows security settings were not changed.", 48, "LimitBar"
End If
