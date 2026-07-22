Public Class PageOtherTest

    <Runtime.InteropServices.DllImport("kernel32.dll", SetLastError:=True)>
    Private Shared Function SetProcessWorkingSetSize(ProcessHandle As IntPtr, MinimumWorkingSetSize As IntPtr, MaximumWorkingSetSize As IntPtr) As Boolean
    End Function

    Public Shared Sub StartCustomDownload(Url As String, FileName As String, Optional Folder As String = Nothing)
        Hint("为便于维护，开源内容中不包含百宝箱功能……")
    End Sub
    Public Shared Sub Jrrp()
        Hint("为便于维护，开源内容中不包含百宝箱功能……")
    End Sub
    Public Shared Sub RubbishClear()
        Try
            DirectoryUtils.Delete(PathTemp & "TaskTemp\")
            DirectoryUtils.Create(PathTemp & "TaskTemp\")
            Hint("临时任务缓存已清理！", HintType.Green)
        Catch ex As Exception
            Logger.Error(ex, "清理临时任务缓存失败", LogBehavior.Toast)
        End Try
    End Sub
    Public Shared Sub MemoryOptimize(ShowHint As Boolean)
        Dim Before = My.Computer.Info.AvailablePhysicalMemory
        MemoryOptimizeInternal(False)
        Dim After = My.Computer.Info.AvailablePhysicalMemory
        If ShowHint Then
            Dim Released = Math.Max(0, CLng(After / 1024 / 1024) - CLng(Before / 1024 / 1024))
            Hint($"内存整理完成，当前可用 {Math.Round(After / 1024 / 1024 / 1024, 1)} GB" &
                 If(Released > 0, $"（增加 {Released} MB）", ""), HintType.Green)
        End If
    End Sub
    Public Shared Sub MemoryOptimizeInternal(ShowHint As Boolean)
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, True, True)
        GC.WaitForPendingFinalizers()
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, True, True)
        Using Current = Process.GetCurrentProcess()
            SetProcessWorkingSetSize(Current.Handle, New IntPtr(-1), New IntPtr(-1))
        End Using
        If ShowHint Then Hint("启动器内存已整理！", HintType.Green)
    End Sub
    Public Shared Function GetRandomCave() As String
        Return "为便于维护，开源内容中不包含百宝箱功能……"
    End Function
    Public Shared Function GetRandomHint() As String
        Return "为便于维护，开源内容中不包含百宝箱功能……"
    End Function
    Public Shared Function GetRandomPresetHint() As String
        Return "为便于维护，开源内容中不包含百宝箱功能……"
    End Function

End Class
