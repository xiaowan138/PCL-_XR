Imports PCLCS.XR

Public Module ModXRTransit

    Public Const XrInstanceName As String = "XR星枢轨道交通-1.20.1-Fabric-0.18.4"
    Public Const XrMinecraftVersion As String = "1.20.1"
    Public Const XrFabricVersion As String = "0.18.4"
    Public Const XrManifestUrl As String = "https://xr875.scrbrbbs.com/api/v1/manifest.json"
    Public Const XrWebsiteUrl As String = "https://mc.scrbrbbs.com/"

    Private XrBusy As Boolean = False
    Private XrUpdateChecked As Boolean = False

    Public Sub XrCheckLauncherUpdate()
        If XrUpdateChecked OrElse Environment.CommandLine.Contains("--test") Then Return
        XrUpdateChecked = True
        RunInNewThread(
        Sub()
            Try
                Dim Json = JObject.Parse(NetRequestByLoader({"https://xr875.scrbrbbs.com/api/v1/launcher.json"}, 20000, True))
                Dim RemoteCode = Json.Value(Of Integer)("version_code")
                If RemoteCode <= VersionCode Then Return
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
        Settings.Set("VersionArgumentIndieV2", True, Instance:=Instance)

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
                                    "XR 同步失败", "使用本地文件启动", "取消", IsWarn:=True) = 1 Then McLaunchStart()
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
            Dim Selected As New List(Of String)
            For Each Pack In Available
                Dim WasSelected = Previous.Any(Function(Name) Name.Equals(Pack.Name, StringComparison.OrdinalIgnoreCase))
                Dim Answer = MyMsgBox(
                    Pack.ToString() & vbCrLf & If(WasSelected, "上次状态：已安装", "上次状态：未安装"),
                    "选择 XR 资源包", "安装", "不安装", "取消全部")
                If Answer = 3 OrElse Answer = 0 Then Throw New OperationCanceledException("已取消资源包选择")
                If Answer = 1 Then Selected.Add(Pack.Name)
            Next
            Return Selected
        End Function)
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
        If String.IsNullOrWhiteSpace(McFolderSelected) OrElse Not DirectoryUtils.Exists(McFolderSelected) Then
            MyMsgBox("请先在 PCL 的版本/游戏文件夹页面选择游戏安装位置，然后再次点击启动。", "选择安装位置")
            FrmMain.PageChange(FormMain.PageType.InstanceSelect)
            Return
        End If
        Dim Request As New McInstallRequest With {
            .NewInstanceName = XrInstanceName,
            .VersionFolder = $"{McFolderSelected}versions\{XrInstanceName}\",
            .MinecraftName = XrMinecraftVersion,
            .FabricVersion = XrFabricVersion
        }
        Settings.Set("LaunchArgumentIndieV2", 4)
        If McInstall(Request) Then
            MyMsgBox("已开始自动下载 Minecraft 1.20.1 与 Fabric Loader 0.18.4。" & vbCrLf &
                     "下载完成后回到启动页再次点击【启动游戏】，启动器会继续同步模组与资源包。",
                     "XR 游戏安装")
            FrmMain.PageChange(FormMain.PageType.DownloadManager)
        End If
    End Sub

End Module
