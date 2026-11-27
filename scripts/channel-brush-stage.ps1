# These messages drive WinForms mouse dispatch without moving the operator's pointer.
function Test-ChannelBrush([bool]$sidebar) {
    if (-not ('ChannelBrushMessages' -as [type])) {
        Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class ChannelBrushMessages {
    [DllImport("user32.dll")]
    public static extern IntPtr SendMessage(IntPtr window, int message, IntPtr keys, IntPtr position);
    [DllImport("user32.dll")]
    public static extern IntPtr GetCapture();
}
'@
    }
    $boxes=Field $form channelBoxes
    $strip=Field $form channels
    $saved=@($boxes | ForEach-Object Checked)
    $errors=@()
    function Check-Mask([int]$expected,[string]$label) {
        $mask=0
        for($j=0;$j -lt 8;$j++){if($boxes[$j].Checked){$mask=$mask -bor (1 -shl $j)}}
        if($mask -ne $expected){throw "$label 实际通道位图 $mask，预期 $expected"}
    }
    function Mouse($id,[int]$index,[int]$keys=1,[switch]$gap) {
        $box=$boxes[$index]
        $point=$box.PointToScreen([Drawing.Point]::new([int]($box.Width/2),[int]($box.Height/2)))
        if($gap){$point.X=$box.PointToScreen([Drawing.Point]::Empty).X-1}
        $control=$box
        $cap=[ChannelBrushMessages]::GetCapture()
        if($id -ne 0x201 -and $cap -ne [IntPtr]::Zero){$control=[Windows.Forms.Control]::FromHandle($cap)}
        $client=$control.PointToClient($point)
        $packed=(($client.Y -band 65535) -shl 16) -bor ($client.X -band 65535)
        [void][ChannelBrushMessages]::SendMessage($control.Handle,$id,[IntPtr]$keys,[IntPtr]$packed)
    }
    try {
        $tops=@($boxes|ForEach-Object Top|Sort-Object -Unique)
        if ($sidebar) {
            if ($tops.Count -ne 2 -or @($boxes|Where-Object Top -eq $tops[0]).Count -ne 4){$errors+='侧栏通道未排成两行四列'}
        } elseif ($tops.Count -ne 1) {$errors+='宽屏设置页八通道没有同排'}
        foreach($box in $boxes){if ($box -isnot [Windows.Forms.CheckBox]){throw "$($box.Name) 失去 CheckBox 契约"}; $box.Checked=$false}
        try {
            Mouse 0x201 0; Check-Mask 1 '按下立即生效'
            Mouse 0x200 7; Check-Mask 255 '快速跨通道'
            Mouse 0x200 3 -gap; Check-Mask 15 '回退到 CH3 左侧间隙'
            Mouse 0x202 3 0; Check-Mask 15 '松开保持区间'
            Mouse 0x201 3; Mouse 0x200 0; Mouse 0x202 0 0; Check-Mask 0 '逆向批量清除'
            Mouse 0x201 2; Mouse 0x202 2 0; Check-Mask 4 '原地单击只切换一次'
            $boxes[6].Checked=$true
            Mouse 0x201 0; Mouse 0x200 7; Mouse 0x200 1; Check-Mask 71 '缩小范围时恢复原有混合状态'
            $cap=[ChannelBrushMessages]::GetCapture()
            $origin=[Windows.Forms.Control]::FromHandle($cap)
            if($null -eq $origin -or $origin.Cursor -ne [Windows.Forms.Cursors]::Hand){throw '拖动时没有手形指针与捕获'}
            $origin.Capture=$false
            Mouse 0x200 7; Check-Mask 71 '捕获丢失后停止拖动'
            if($origin.Cursor -eq [Windows.Forms.Cursors]::Hand){throw '捕获丢失后鼠标没有复位'}
            $box=$boxes[0]
            [void][ChannelBrushMessages]::SendMessage($box.Handle,0x100,[IntPtr]32,[IntPtr]1)
            [void][ChannelBrushMessages]::SendMessage($box.Handle,0x101,[IntPtr]32,[IntPtr]1)
            Check-Mask 70 '捕获丢失后的键盘空格'
            # The packaged EXE's UIA TogglePattern is verified by rounds-stage.
            # This hosted form exercises the underlying accessible default action.
            $box.AccessibilityObject.DoDefaultAction()
            Check-Mask 71 '捕获丢失后的辅助功能切换'
            $box.Enabled=$false
            try { Mouse 0x201 0; Mouse 0x200 7; Mouse 0x202 7 0; Check-Mask 71 '禁用通道不得开始刷选' }
            finally { $box.Enabled=$true }
        } catch {$errors+=$_.Exception.Message}
        if($errors.Count){throw ($errors -join '；')}
    } finally {
        foreach($box in $boxes){if($box.Capture){$box.Capture=$false}}
        for($j=0;$j -lt 8;$j++){$boxes[$j].Checked=$saved[$j]}
    }
}
