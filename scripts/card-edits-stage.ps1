# A private simulated form keeps the test's mode, card models and acquisition out of the screenshot fixture.
function Test-LinkedCardEdits {
    $request=[Activator]::CreateInstance($asm.GetType('ArtCapture.LaunchRequest'),$true)
    $request.Simulate=$true; $request.Cards=5
    $request.SimStepMs=20; $request.SimLastMs=3000
    $request.InitialPoints=50; $request.InitialPreTrigger=10
    $session=$asm.GetType('ArtCapture.AppSession').GetMethod('Create').Invoke($null,@($request))
    $editorForm=[Activator]::CreateInstance($asm.GetType('ArtCapture.MainForm'),@($session))
    function Shortcut([Windows.Forms.Keys]$key) {
        $keys=[Windows.Forms.Keys]::Control -bor [Windows.Forms.Keys]::Shift -bor $key
        [void](Call $editorForm ProcessCmdKey @([Windows.Forms.Message]::new(),$keys))
    }
    function Assert-EditNote([string]$expected) {
        if($note.Text -ne $expected){throw "联动提示错误，预期「$expected」，实际「$($note.Text)」"}
    }
    try {
        $editorForm.Show();Pump
        $cards=Field $editorForm rows
        $note=Field $editorForm actionNote
        $link=$editorForm.Controls.Find('linkCardEdits',$true) | Select-Object -First 1
        (Field $cards[1] thresholdBox).Value=120
        if((Field $cards[0] thresholdBox).Value -ne 0){throw '联动默认关闭时改动了其他卡'}
        if(!$link -or $link.Checked){throw '缺少默认关闭的联动同改开关'}
        Shortcut L
        if(!$link.Checked -or $note.Text -notmatch '开启'){throw 'Ctrl+Shift+L 未开启联动或缺少提示'}
        Assert-EditNote '已开启全部 5 张卡联动同改：修改任一卡的量程或触发设置将实时同步。'
        $section=Field $editorForm cardsPanel
        $cardList=Field $editorForm cardFlow
        if(!$cardList.Visible -or $cardList.Left -lt 1 -or $cardList.Right -ge $section.ClientSize.Width){
            throw "卡列表遮住联动边框，列表区域=$($cardList.Bounds)，面板宽=$($section.ClientSize.Width)"
        }
        (Field $cards[2] edgeBox).SelectedIndex=1
        Assert-EditNote '已联动同步 4 张卡的边沿。'
        if((Field $cards[0] thresholdBox).Value -ne 0 -or (Field $cards[1] thresholdBox).Value -ne 120){throw '联动边沿时意外改动阈值'}
        (Field $cards[3] thresholdBox).Value=150
        Assert-EditNote '已联动同步 4 张卡的阈值。'
        (Field $cards[2] channelBox).SelectedIndex=5
        Assert-EditNote '已联动同步 4 张卡的通道。'
        (Field $cards[1] rangeBox).SelectedItem='±10 V'
        if($note.Text -notmatch '3 张卡不支持'){throw "量程不兼容提示错误 $($note.Text)"}
        foreach($card in $cards){
            $expected=if($card.ModelName -eq 'PXIe8586-D0'){'±10 V'}else{'±1 V'}
            if((Field $card rangeBox).Text -ne $expected -or (Field $card channelBox).SelectedIndex -ne 5 -or
                (Field $card thresholdBox).Value -ne 150 -or (Field $card edgeBox).SelectedIndex -ne 1){throw '跨型号单字段或量程联动错误'}
        }
        (Field $cards[4] sourceBox).SelectedIndex=1
        Assert-EditNote '已联动同步 4 张卡的触发方式。'
        foreach($card in $cards){
            if((Field $card sourceBox).SelectedIndex -ne 1 -or (Field $card channelBox).Enabled -or (Field $card thresholdBox).Enabled){throw 'PFI 传播未刷新触发子控件'}
        }
        (Field $cards[2] sourceBox).SelectedIndex=0
        (Field $cards[0] modelBox).SelectedIndex=2
        if((Field $cards[1] rangeBox).Text -ne '±10 V'){throw '型号更新造成量程意外传播'}
        (Field $cards[0] modelBox).SelectedIndex=1

        (Field $editorForm modeCombo).SelectedIndex=2
        (Field $editorForm targetCombo).SelectedIndex=1
        $beforeMasterEdit=$note.Text
        (Field $cards[1] thresholdBox).Value=330
        Assert-EditNote $beforeMasterEdit
        foreach($card in @($cards[0],$cards[2],$cards[3],$cards[4])){
            if((Field $card thresholdBox).Enabled -or (Field $card thresholdBox).Value -ne 150){throw '主卡阈值覆盖了禁用的从卡'}
        }
        (Field $editorForm modeCombo).SelectedIndex=0
        Shortcut L
        if($link.Checked -or $note.Text -notmatch '关闭'){throw 'Ctrl+Shift+L 未关闭联动'}
        Assert-EditNote '已关闭联动同改，各卡恢复独立设置。'
        (Field $cards[0] thresholdBox).Value=241
        (Field $cards[0] rangeBox).SelectedIndex=1
        Shortcut L
        Shortcut Y
        if((Field $cards[2] thresholdBox).Value -ne 241 -or (Field $cards[1] thresholdBox).Value -ne 330 -or
           (Field $cards[3] rangeBox).Text -ne '±10 V'){throw '整卡快捷同步误触字段联动或覆盖不兼容卡'}
        # PerformClick ignores hidden buttons. Application shortcuts must work with the sidebar closed as well.
        $section.Hide()
        Shortcut L
        (Field $cards[0] thresholdBox).Value=250
        Shortcut Y
        if($link.Checked -or (Field $cards[2] thresholdBox).Value -ne 250){throw '设置区收起时快捷键失效'}
        $section.Show()
        Shortcut L
        (Field $editorForm startButton).PerformClick()
        if(!(Field $editorForm rounds).CanEndWait -or $link.Enabled -or (Field $editorForm syncCards).Enabled){throw '采集中仍可启动联动同步'}
        (Field $cards[0] thresholdBox).Value=210
        Shortcut L;Shortcut Y
        if(!$link.Checked -or (Field $cards[2] thresholdBox).Value -ne 250){throw '采集等待中传播了编辑或快捷键'}
        (Field $editorForm endButton).PerformClick()
    } finally {$editorForm.Dispose();Pump}
    'CARD EDITS OK'
}
