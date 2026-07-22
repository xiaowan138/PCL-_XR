Imports PCLCS.XR

Public Module ModXRTransit

    Public Const XrInstanceName As String = "XR星枢轨道交通-1.20.1-Fabric-0.18.4"
    Public Const XrMinecraftVersion As String = "1.20.1"
    Public Const XrFabricVersion As String = "0.18.4"
    Public Const XrManifestUrl As String = "https://xr875.scrbrbbs.com/api/v1/manifest.json"
    Public Const XrWebsiteUrl As String = "https://mc.scrbrbbs.com/"
    Public Const XrServerAddress As String = "mtr.scrbrbbs.com"
    Public Const XrServerFallbackHost As String = "mc13.yldw.net"
    Public Const XrServerFallbackPort As Integer = 11083
    Public Const XrLauncherVersionCode As Integer = 411

    Private XrBusy As Boolean = False
    Private XrUpdateChecked As Boolean = False
    Private XrBootstrapStarted As Boolean = False
    Private XrInstallInProgress As Boolean = False

    ''' <summary>将游戏目录固定为启动器旁边的 .minecraft-XR。</summary>
    Public Sub XrConfigureLocalGameFolder()
        Dim Folder = PathUtils.AddSlashSuffix(Paths.Base & ".minecraft-XR")
        DirectoryUtils.Create(Folder)
        McFolderSelected = Folder
        Settings.Set("LaunchFolderSelect", Folder.Replace(Paths.Base, "$"))
        Settings.Set("UiHiddenPageDownload", False)
        Settings.Set("LaunchArgumentIndieV2", 0)
    End Sub

    ''' <summary>启动器打开后自动安装游戏并同步 XR 文件。</summary>
    Public Sub XrAutoBootstrap()
        If XrBootstrapStarted OrElse Environment.CommandLine.Contains("--test") Then Return
        XrBootstrapStarted = True
        XrConfigureLocalGameFolder()
        Dim Instance = XrGetInstalledInstance()
        If Instance Is Nothing Then
            XrInstallGame()
        Else
            McInstanceSelected = Instance
            Settings.Set("VersionArgumentIndieV2", False, Instance:=Instance)
            XrRunSync(Instance, True, False)
        End If
    End Sub

    Public Sub XrCheckLauncherUpdate()
        If XrUpdateChecked OrElse Environment.CommandLine.Contains("--test") Then Return
        XrUpdateChecked = True
        RunInNewThread(
        Sub()
            Try
                Dim Json = JObject.Parse(NetRequestByLoader({"https://xr875.scrbrbbs.com/api/v1/launcher.json"}, 20000, True))
                Dim RemoteCode = Json.Value(Of Integer)("version_code")
                If RemoteCode <= XrLauncherVersionCode Then Return
                Dim RemoteVersion = If(Json.Value(Of String)("version"), RemoteCode.ToString())
                Dim DownloadUrl = Json.Value(Of String)("download_url")
                Dim Hash = If(Json.Value(Of String)("hash"), Json.Value(Of String)("sha256"))
                If Hash IsNot Nothing AndAlso Hash.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) Then Hash = Hash.Substring(7)
                Dim Size = Json.Value(Of Long?)("size").GetValueOrDefault(-1)
                If String.IsNullOrWhiteSpace(DownloadUrl) Then Throw New InvalidDataException("启动器更新清单缺少 download_url")
                Dim Confirm = RunInUiWait(Function() MyMsgBox(
                    $"发现 PCL2_XR星枢轨道交通新版本 {RemoteVersion}。" & vbCrLf & vbCrLf &
                    If(String.IsNullOrWhiteSpace(Json.Value(Of String)("changelog")), "", "更新内容：" & Json.Value(Of String)("changelog") & vbCrLf & vbCrLf) &
                    "是否立即下载并自动更新？",
                    "XR 启动器更新", "立即更新", "以后再说"))
                If Confirm <> 1 Then Return
                Dim NewExe = PathTemp & "XRLauncherUpdate.exe"
                XrSetStatus("正在下载启动器更新……", 0)
                NetDownloadByLoader(DownloadUrl, NewExe, Check:=New FileChecker With {.ActualSize = Size, .Hash = Hash})
                XrSetStatus("更新下载完成，正在重启……", 100)
                Dim Info As New ProcessStartInfo With {
                    .FileName = NewExe,
                    .Arguments = $"--update {Process.GetCurrentProcess().Id} ""{PathExe}"" ""{NewExe}"" true",
                    .UseShellExecute = False,
                    .CreateNoWindow = True,
                    .WorkingDirectory = Path.GetDirectoryName(NewExe)
                }
                Process.Start(Info)
                RunInUi(Sub() FrmMain.EndProgram(False))
            Catch ex As Exception
                Logger.Warn(ex, "检查 XR 启动器更新失败")
            End Try
        End Sub, "XR Launcher Update", ThreadPriority.BelowNormal)
    End Sub

    Public Sub XrPrepareAndLaunch()
        If XrBusy Then
            Hint("XR 文件正在同步，请稍候……", HintType.Blue)
            Return
        End If
        Dim Instance = XrGetInstalledInstance()
        If Instance Is Nothing Then
            XrInstallGame()
            Return
        End If
        McInstanceSelected = Instance
        Settings.Set("VersionArgumentIndieV2", False, Instance:=Instance)

        Dim Choice = MyMsgBox(
            "启动前请选择本次资源包处理方式。模组会始终自动校验并增量同步。" & vbCrLf &
            "你也可以随时在启动页右侧的【XR 星枢轨道交通】卡片中重新选择。",
            "XR 资源包", "选择资源包并同步", "按上次选择继续", "取消")
        If Choice = 3 OrElse Choice = 0 Then Return
        XrRunSync(Instance, Choice = 1, True)
    End Sub

    Public Sub XrSyncOnly(ForcePackSelection As Boolean)
        If XrBusy Then
            Hint("XR 文件正在同步，请稍候……", HintType.Blue)
            Return
        End If
        Dim Instance = XrGetInstalledInstance()
        If Instance Is Nothing Then
            XrInstallGame()
            Return
        End If
        XrRunSync(Instance, ForcePackSelection, False)
    End Sub

    Private Sub XrRunSync(Instance As McInstance, ForcePackSelection As Boolean, LaunchAfterSync As Boolean)
        XrBusy = True
        XrSetStatus("正在连接 XR 更新源……", 0)
        RunInNewThread(
        Sub()
            Try
                Dim Store As New SettingsStore()
                Dim Config = Store.Load()
                Config.GameDirectory = Instance.PathIndie
                Config.SourceUrl = XrManifestUrl
                Config.IncludeResourcePacks = True
                Config.ForceResourcePackSelection = ForcePackSelection
                Dim Engine As New SyncEngine(AddressOf XrReportProgress, AddressOf XrSelectResourcePacks)
                Dim Result = Engine.Run(Config)
                Store.Save(Config)
                XrPrepareGamePreferences(Instance, Result.SelectedResourcePacks)
                XrSetStatus($"同步完成：{Result.Version}", 100)
                RunInUi(
                Sub()
                    XrBusy = False
                    Hint("XR 模组与资源包已同步完成！", HintType.Green)
                    If LaunchAfterSync Then McLaunchStart()
                End Sub)
            Catch ex As Exception
                Logger.Error(ex, "XR 模组与资源包同步失败")
                RunInUi(
                Sub()
                    XrBusy = False
                    XrSetStatus("同步失败：" & ex.Message, 0)
                    If LaunchAfterSync AndAlso DirectoryUtils.Exists(Instance.PathIndie & "mods\") Then
                        If MyMsgBox("无法连接 XR 更新源：" & ex.Message & vbCrLf & vbCrLf &
                                    "是否使用已经安装在本地的文件继续启动？",
                                    "XR 同步失败", "使用本地文件启动", "取消", IsWarn:=True) = 1 Then
                            XrPrepareGamePreferences(Instance, New SettingsStore().Load().SelectedResourcePacks)
                            McLaunchStart()
                        End If
                    Else
                        MyMsgBox(ex.Message, "XR 同步失败", IsWarn:=True)
                    End If
                End Sub)
            End Try
        End Sub, "XR Sync", ThreadPriority.Normal)
    End Sub

    Private Sub XrReportProgress(Progress As SyncProgress)
        XrSetStatus($"{Progress.Phase}  {Progress.Percent}%" &
                    If(String.IsNullOrWhiteSpace(Progress.Detail), "", vbCrLf & Progress.Detail), Progress.Percent)
    End Sub

    Private Sub XrSetStatus(Text As String, Percent As Integer)
        RunInUi(
        Sub()
            If FrmLaunchRight IsNot Nothing Then FrmLaunchRight.SetXRStatus(Text, Percent)
        End Sub)
    End Sub

    Private Function XrSelectResourcePacks(Available As List(Of ResourcePackOption), Previous As List(Of String), FirstSelection As Boolean) As List(Of String)
        Return RunInUiWait(
        Function() As List(Of String)
            Dim Selected = MyMsgBoxResourcePacks(Available, Previous)
            If Selected Is Nothing Then Throw New OperationCanceledException("已取消资源包选择")
            Return Selected
        End Function)
    End Function

    ''' <summary>自动启用 XR 资源包，并将官方服务器写入多人游戏列表。</summary>
    Private Sub XrPrepareGamePreferences(Instance As McInstance, SelectedResourcePacks As IEnumerable(Of String))
        Try
            Dim OptionsFile = Instance.PathIndie & "options.txt"
            Dim Enabled = XrReadOptionsList(OptionsFile, "resourcePacks")
            Dim AcceptedIncompatible = XrReadOptionsList(OptionsFile, "incompatibleResourcePacks")
            If Not Enabled.Any(Function(Item) String.Equals(Item.Value(Of String), "vanilla", StringComparison.OrdinalIgnoreCase)) Then
                Enabled.Insert(0, "vanilla")
            End If
            For Each PackName In If(SelectedResourcePacks, Enumerable.Empty(Of String)())
                If String.IsNullOrWhiteSpace(PackName) Then Continue For
                Dim Entry = "file/" & PackName.Replace("\", "/")
                If Not Enabled.Any(Function(Item) String.Equals(Item.Value(Of String), Entry, StringComparison.OrdinalIgnoreCase)) Then Enabled.Add(Entry)
                If Not AcceptedIncompatible.Any(Function(Item) String.Equals(Item.Value(Of String), Entry, StringComparison.OrdinalIgnoreCase)) Then AcceptedIncompatible.Add(Entry)
            Next
            WriteIni(OptionsFile, "resourcePacks", Enabled.ToString(Newtonsoft.Json.Formatting.None))
            WriteIni(OptionsFile, "incompatibleResourcePacks", AcceptedIncompatible.ToString(Newtonsoft.Json.Formatting.None))
            IniClearCache(OptionsFile)
            Logger.Info($"已自动启用 {Math.Max(0, Enabled.Count - 1)} 个 XR 资源包")
        Catch ex As Exception
            Logger.Warn(ex, "自动启用 XR 资源包失败")
        End Try

        Try
            If XrMinecraftServerList.EnsureServer(Instance.PathIndie, "XR星枢轨道交通", XrServerAddress) Then
                Logger.Info("已将 XR 官方服务器加入多人游戏列表")
            End If
        Catch ex As Exception
            Logger.Warn(ex, "写入 XR 官方服务器列表失败")
        End Try
    End Sub

    Private Function XrReadOptionsList(FilePath As String, Key As String) As JArray
        Try
            Dim Raw = ReadIni(FilePath, Key, "[]")
            If String.IsNullOrWhiteSpace(Raw) Then Return New JArray
            Return JArray.Parse(Raw)
        Catch
            Return New JArray
        End Try
    End Function

    Private Function XrGetInstalledInstance() As McInstance
        If String.IsNullOrWhiteSpace(McFolderSelected) Then Return Nothing
        Dim Path = McFolderSelected & "versions\" & XrInstanceName & "\"
        If Not DirectoryUtils.Exists(Path) Then Return Nothing
        Dim Instance As New McInstance(Path)
        If Not Instance.Check() Then Return Nothing
        Return Instance
    End Function

    Public Sub XrInstallGame()
        If XrInstallInProgress Then Return
        XrConfigureLocalGameFolder()
        Dim Request As New McInstallRequest With {
            .NewInstanceName = XrInstanceName,
            .VersionFolder = $"{McFolderSelected}versions\{XrInstanceName}\",
            .MinecraftName = XrMinecraftVersion,
            .FabricVersion = XrFabricVersion
        }
        Try
            Dim SubLoaders = McInstallLoader(Request)
            If SubLoaders Is Nothing Then Return
            Dim Loader As New LoaderCombo(Of String)(Request.NewInstanceName & " 自动安装", SubLoaders) With {
                .OnStateChanged = AddressOf XrInstallState
            }
            AddHandler Loader.ProgressChanged,
                Sub(NewProgress As Double, OldProgress As Double)
                    Dim Percent = CInt(Math.Max(0, Math.Min(100, NewProgress * 100)))
                    XrSetStatus($"正在自动安装 Minecraft 1.20.1 与 Fabric 0.18.4  {Percent}%", Percent)
                End Sub
            XrInstallInProgress = True
            XrSetStatus("正在准备自动安装 Minecraft 1.20.1……", 0)
            Loader.Start(Request.VersionFolder)
        Catch ex As Exception
            XrInstallInProgress = False
            Logger.Error(ex, "启动 XR 游戏自动安装失败", LogBehavior.Alert)
        End Try
    End Sub

    Private Sub XrInstallState(Loader As LoaderBase)
        If Loader.State = LoadState.Loading OrElse Loader.State = LoadState.Waiting Then Return
        McInstallState(Loader)
        If Loader.State <> LoadState.Finished Then
            XrInstallInProgress = False
            XrSetStatus("Minecraft 自动安装失败，请查看日志", 0)
            Return
        End If
        XrSetStatus("游戏安装完成，正在自动同步模组与资源包……", 100)
        RunInNewThread(
        Sub()
            Try
                Thread.Sleep(500)
                McInstanceListLoader.WaitForExit()
                Dim Instance = XrGetInstalledInstance()
                If Instance Is Nothing Then Throw New IOException("安装完成后未能加载 XR 游戏版本")
                RunInUi(
                Sub()
                    XrInstallInProgress = False
                    McInstanceSelected = Instance
                    Settings.Set("VersionArgumentIndieV2", False, Instance:=Instance)
                    If FrmLaunchLeft IsNot Nothing Then FrmLaunchLeft.RefreshButtonsUI()
                    XrRunSync(Instance, True, False)
                End Sub)
            Catch ex As Exception
                XrInstallInProgress = False
                Logger.Error(ex, "XR 游戏安装后的自动同步准备失败", LogBehavior.Alert)
            End Try
        End Sub, "XR Install Finish", ThreadPriority.Normal)
    End Sub

End Module
