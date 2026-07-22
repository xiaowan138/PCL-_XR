Imports System.Windows.Threading

Public Class PageSetupOptimize

    Private WithEvents StatusTimer As New DispatcherTimer With {.Interval = TimeSpan.FromSeconds(3)}

    Private Sub PageSetupOptimize_Loaded(sender As Object, e As RoutedEventArgs) Handles Me.Loaded
        PanBack.ScrollToHome()
        SettingService.RefreshSettings(Me)
        RefreshMemoryStatus()
        StatusTimer.Start()
    End Sub

    Private Sub PageSetupOptimize_Unloaded(sender As Object, e As RoutedEventArgs) Handles Me.Unloaded
        StatusTimer.Stop()
    End Sub

    Private Sub StatusTimer_Tick() Handles StatusTimer.Tick
        RefreshMemoryStatus()
    End Sub

    Private Sub RefreshMemoryStatus()
        Dim Total = My.Computer.Info.TotalPhysicalMemory
        Dim Available = My.Computer.Info.AvailablePhysicalMemory
        Dim Used = Total - Available
        LabMemory.Text = $"已使用 {Math.Round(Used / 1024 / 1024 / 1024, 1)} GB  /  总计 {Math.Round(Total / 1024 / 1024 / 1024, 1)} GB"
        ProgressMemory.Value = If(Total = 0, 0, Used * 100.0 / Total)
    End Sub

    Private Sub BtnAutoMemory_Click() Handles BtnAutoMemory.Click
        Settings.Set("LaunchRamType", 0)
        If FrmSetupLaunch IsNot Nothing Then PageSetupLaunch.UpdateRamType()
        Hint("已启用 PCL 自动内存分配！", HintType.Green)
    End Sub

    Private Sub BtnOpenLaunchSettings_Click() Handles BtnOpenLaunchSettings.Click
        FrmSetupLeft.ItemLaunch.SetChecked(True, True, False)
    End Sub

    Private Sub BtnOptimizeNow_Click() Handles BtnOptimizeNow.Click
        BtnOptimizeNow.IsEnabled = False
        RunInNewThread(
        Sub()
            PageOtherTest.MemoryOptimize(True)
            RunInUi(
            Sub()
                BtnOptimizeNow.IsEnabled = True
                RefreshMemoryStatus()
            End Sub)
        End Sub, "XR Memory Optimize", ThreadPriority.BelowNormal)
    End Sub

    Private Sub BtnClearCache_Click() Handles BtnClearCache.Click
        RunInNewThread(Sub() PageOtherTest.RubbishClear(), "XR Cache Clear", ThreadPriority.BelowNormal)
    End Sub

End Class
