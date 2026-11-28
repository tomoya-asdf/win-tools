Option Explicit

#If VBA7 Then
Private Declare PtrSafe Function OpenProcess Lib "kernel32" (ByVal access As Long, ByVal inherit As Long, ByVal processId As Long) As LongPtr
Private Declare PtrSafe Function WaitForSingleObject Lib "kernel32" (ByVal handle As LongPtr, ByVal milliseconds As Long) As Long
Private Declare PtrSafe Function GetExitCodeProcess Lib "kernel32" (ByVal handle As LongPtr, ByRef code As Long) As Long
Private Declare PtrSafe Function TerminateProcess Lib "kernel32" (ByVal handle As LongPtr, ByVal code As Long) As Long
Private Declare PtrSafe Function CloseHandle Lib "kernel32" (ByVal handle As LongPtr) As Long
Private Declare PtrSafe Sub Sleep Lib "kernel32" (ByVal milliseconds As Long)
#Else
Private Declare Function OpenProcess Lib "kernel32" (ByVal access As Long, ByVal inherit As Long, ByVal processId As Long) As Long
Private Declare Function WaitForSingleObject Lib "kernel32" (ByVal handle As Long, ByVal milliseconds As Long) As Long
Private Declare Function GetExitCodeProcess Lib "kernel32" (ByVal handle As Long, ByRef code As Long) As Long
Private Declare Function TerminateProcess Lib "kernel32" (ByVal handle As Long, ByVal code As Long) As Long
Private Declare Function CloseHandle Lib "kernel32" (ByVal handle As Long) As Long
Private Declare Sub Sleep Lib "kernel32" (ByVal milliseconds As Long)
#End If

Public Function IsPackage(ByVal path As String) As Boolean
    Dim extension As String
    extension = LCase$(Mid$(path, InStrRev(path, ".") + 1))
    Select Case extension
        Case "xlsx", "xlsm", "xltx", "xltm", "xlam": IsPackage = True
    End Select
End Function

Public Function ReadPackages(ByVal candidates As Collection, ByRef completed As Long) As Object
    Dim fs As Object, results As Object, manifest As Object, text As Object, xml As Object, book As Object
    Dim entry As Variant, folder As String, command As String, count As Long
    Dim processId As Long, exitCode As Long, number As Long, message As String, waitResult As Long
#If VBA7 Then
    Dim process As LongPtr
#Else
    Dim process As Long
#End If
    On Error GoTo Failed
    Set fs = CreateObject("Scripting.FileSystemObject")
    Set results = CreateObject("Scripting.Dictionary")
    results.CompareMode = vbTextCompare
    For Each entry In candidates
        If IsPackage(CStr(entry(0))) Then count = count + 1
    Next entry
    If count = 0 Then Set ReadPackages = results: Exit Function
    folder = fs.BuildPath(fs.GetSpecialFolder(2), fs.GetTempName())
    fs.CreateFolder folder
    Set manifest = fs.CreateTextFile(folder & "\input.txt", True, True)
    For Each entry In candidates
        If IsPackage(CStr(entry(0))) Then manifest.WriteLine CStr(entry(0))
    Next entry
    manifest.Close
    Set text = fs.CreateTextFile(folder & "\reader.ps1", True, True)
    text.Write SheetPackageScript.Source()
    text.Close
    command = Quote(Environ$("SystemRoot") & "\System32\WindowsPowerShell\v1.0\powershell.exe") & _
        " -NoProfile -NonInteractive -ExecutionPolicy Bypass -File " & Quote(folder & "\reader.ps1") & _
        " -Manifest " & Quote(folder & "\input.txt") & " -OutputPath " & Quote(folder & "\output.xml") & _
        " -ProgressPath " & Quote(folder & "\progress.txt")
    processId = Shell(command, vbHide)
    process = OpenProcess(&H101001, 0, processId)
    If process = 0 Then Err.Raise vbObjectError + 706, , "ファイル読み取りプロセスを確認できません。"
    Do
        waitResult = WaitForSingleObject(process, 0)
        If waitResult = 0 Then Exit Do
        If waitResult <> 258 Then Err.Raise vbObjectError + 706, , "ファイル読み取りプロセスの待機に失敗しました。"
        completed = ReadProgress(fs, folder & "\progress.txt", completed)
        InventoryCommon.ShowProgress completed, candidates.Count, "シート情報をファイルから読み取り中"
        DoEvents
        Sleep 50
    Loop
    If GetExitCodeProcess(process, exitCode) = 0 Or exitCode <> 0 Then _
        Err.Raise vbObjectError + 706, , "ファイル読み取りに失敗しました。Windows PowerShellを実行できるか確認してください。"
    Set xml = CreateObject("MSXML2.DOMDocument.6.0")
    xml.async = False
    xml.resolveExternals = False
    If Not xml.Load(folder & "\output.xml") Then Err.Raise vbObjectError + 706, , "シート情報の読み取り結果が不正です。"
    For Each book In xml.DocumentElement.ChildNodes
        results.Add CStr(book.getAttribute("path")), book
    Next book
    completed = results.Count
    Set ReadPackages = results
Cleanup:
    On Error Resume Next
    If process <> 0 Then
        If WaitForSingleObject(process, 0) = 258 Then
            TerminateProcess process, 1
            WaitForSingleObject process, 5000
        End If
        CloseHandle process
    End If
    If Not manifest Is Nothing Then manifest.Close
    If Not text Is Nothing Then text.Close
    If Len(folder) > 0 Then fs.DeleteFolder folder, True
    On Error GoTo 0
    If number <> 0 Then Err.Raise number, , message
    Exit Function
Failed:
    number = Err.Number: message = Err.Description
    Resume Cleanup
End Function

Private Function ReadProgress(ByVal fs As Object, ByVal path As String, ByVal previous As Long) As Long
    Dim stream As Object
    ReadProgress = previous
    On Error GoTo Finish
    Set stream = fs.OpenTextFile(path, 1)
    ReadProgress = CLng(stream.ReadAll)
Finish:
    On Error Resume Next
    If Not stream Is Nothing Then stream.Close
End Function

Private Function Quote(ByVal value As String) As String
    Quote = Chr$(34) & value & Chr$(34)
End Function
