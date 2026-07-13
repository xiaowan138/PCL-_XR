Public Class ResourcePackSelectionDialogData
    Public Available As List(Of PCLCS.XR.ResourcePackOption)
    Public Previous As HashSet(Of String)
End Class

Public Class MyMsgResourcePacks

    Private ReadOnly MyConverter As MyMsgBoxConverter
    Private ReadOnly DialogData As ResourcePackSelectionDialogData
    Private ReadOnly Uuid As Integer = GetUuid()
    Private ReadOnly CheckBoxes As New List(Of MyCheckBox)

    Public Sub New(Converter As MyMsgBoxConverter)
        InitializeComponent()
        MyConverter = Converter
        DialogData = DirectCast(Converter.Content, ResourcePackSelectionDialogData)
        LabTitle.Text = Converter.Title
        BtnConfirm.Text = Converter.Button1
        BtnCancel.Text = Converter.Button2
        For Each Pack In DialogData.Available
            Dim Item As New MyCheckBox With {
                .Text = Pack.ToString(),
                .Tag = Pack.Name,
                .Height = 30,
                .Margin = New Thickness(0, 2, 0, 2),
                .Checked = DialogData.Previous.Contains(Pack.Name)
            }
            AddHandler Item.Change, AddressOf SelectionChanged
            CheckBoxes.Add(Item)
            PanSelection.Children.Add(Item)
        Next
        RefreshCount()
    End Sub

    Private Sub Load() Handles Me.Loaded
        Opacity = 0
        AniStart(AaColor(FrmMain.PanMsg, Grid.BackgroundProperty, New MyColor(90, 0, 0, 0) - FrmMain.PanMsg.Background, 200), "PanMsg Background")
        AniStart({
            AaOpacity(Me, 1, 120, 60),
            AaDouble(Sub(i) TransformPos.Y += i, -TransformPos.Y, 300, 60, New AniEaseOutBack(AniEasePower.Weak)),
            AaDouble(Sub(i) TransformRotate.Angle += i, -TransformRotate.Angle, 300, 60, New AniEaseOutFluent(AniEasePower.Weak))
        }, "MyMsgBox " & Uuid)
        Logger.Info($"资源包多选弹窗：{CheckBoxes.Count} 项")
    End Sub

    Private Sub SelectionChanged(sender As Object, user As Boolean)
        RefreshCount()
    End Sub

    Private Sub RefreshCount()
        LabCount.Text = $"已选择 {CheckBoxes.Where(Function(Item) Item.Checked).Count()} / {CheckBoxes.Count}"
    End Sub

    Private Sub BtnAll_Click() Handles BtnAll.Click
        For Each Item In CheckBoxes
            Item.SetChecked(True, False)
        Next
        RefreshCount()
    End Sub

    Private Sub BtnNone_Click() Handles BtnNone.Click
        For Each Item In CheckBoxes
            Item.SetChecked(False, False)
        Next
        RefreshCount()
    End Sub

    Private Sub BtnRestore_Click() Handles BtnRestore.Click
        For Each Item In CheckBoxes
            Item.SetChecked(DialogData.Previous.Contains(CStr(Item.Tag)), False)
        Next
        RefreshCount()
    End Sub

    Private Sub BtnConfirm_Click() Handles BtnConfirm.Click
        If MyConverter.IsExited Then Return
        MyConverter.IsExited = True
        MyConverter.Result = CheckBoxes.Where(Function(Item) Item.Checked).Select(Function(Item) CStr(Item.Tag)).ToList()
        CloseDialog()
    End Sub

    Private Sub BtnCancel_Click() Handles BtnCancel.Click
        If MyConverter.IsExited Then Return
        MyConverter.IsExited = True
        MyConverter.Result = Nothing
        CloseDialog()
    End Sub

    Private Sub CloseDialog()
        MyConverter.WaitFrame.Continue = False
        Interop.ComponentDispatcher.PopModal()
        AniStart({
            AaCode(Sub()
                       If Not WaitingMyMsgBox.Any() Then
                           AniStart(AaColor(FrmMain.PanMsg, Grid.BackgroundProperty, New MyColor(0, 0, 0, 0) - FrmMain.PanMsg.Background, 200, Ease:=New AniEaseOutFluent(AniEasePower.Weak)))
                       End If
                   End Sub, 30),
            AaOpacity(Me, -Opacity, 80, 20),
            AaDouble(Sub(i) TransformPos.Y += i, 20 - TransformPos.Y, 150, 0, New AniEaseOutFluent),
            AaDouble(Sub(i) TransformRotate.Angle += i, 6 - TransformRotate.Angle, 150, 0, New AniEaseInFluent(AniEasePower.Weak)),
            AaCode(Sub() CType(Parent, Grid).Children.Remove(Me), , True)
        }, "MyMsgBox " & Uuid)
    End Sub

    Private Sub Drag(sender As Object, e As MouseButtonEventArgs) Handles PanBorder.MouseLeftButtonDown, LabTitle.MouseLeftButtonDown
        On Error Resume Next
        If e.GetPosition(ShapeLine).Y <= 2 Then FrmMain.DragMove()
    End Sub

End Class
