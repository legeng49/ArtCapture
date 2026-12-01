using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        SectionCard BuildCards()
        {
            SectionCard box = new SectionCard();
            box.Text = "采集卡";
            box.Dock = DockStyle.Fill;
            box.BackColor = Color.White;

            Panel footer = detailsPanel = new Panel {Name="detailsPanel"};
            footer.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (var pen = new Pen(UiTheme.Current.Divider))
                    e.Graphics.DrawLine(pen, 0, 0, footer.ClientSize.Width, 0);
            };
            footer.Dock = DockStyle.Bottom;
            footer.Height = 134;
            orderLogLabel = new Label();
            orderLogLabel.Name = "orderLog";
            orderLogLabel.AutoSize = false;
            orderLogLabel.Location = new Point(10, 2);
            orderLogLabel.Size = new Size(1040, 20);
            orderLogLabel.Text = "顺序：尚未开始";
            recordSummaryLabel = new Label();
            recordSummaryLabel.Name = "recordSummary";
            recordSummaryLabel.AutoSize = false;
            recordSummaryLabel.Location = new Point(10, 22);
            recordSummaryLabel.Size = new Size(1040, 20);
            recordSummaryLabel.Text = "记录摘要：尚无完成记录";
            statsLabel = new Label();
            statsLabel.Name = "deviceStats";
            statsLabel.AutoSize = false;
            statsLabel.Location = new Point(10, 42);
            statsLabel.Size = new Size(1040, 18);
            statsLabel.Text = "资源：无";
            historyLabel = new Label();
            historyLabel.Name = "historyDetail";
            historyLabel.AutoSize = false;
            historyLabel.Location = new Point(10, 60);
            historyLabel.Size = new Size(1040, 34);
            historyLabel.Text = "历史明细：无";
            lateLogLabel = new Label();
            lateLogLabel.Name = "lateLog";
            lateLogLabel.AutoSize = false;
            lateLogLabel.Location = new Point(10, 94);
            lateLogLabel.Size = new Size(1040, 18);
            lateLogLabel.Text = "迟到：无";
            plotFooter = new Label();
            plotFooter.Name = "plotFooter";
            plotFooter.AutoSize = false;
            plotFooter.Location = new Point(10, 112);
            plotFooter.Size = new Size(1040, 18);
            plotFooter.Text = "当前没有波形图框。";
            Color footerColor = Color.FromArgb(100, 116, 139);
            orderLogLabel.ForeColor = footerColor;
            recordSummaryLabel.ForeColor = footerColor;
            statsLabel.ForeColor = footerColor;
            historyLabel.ForeColor = footerColor;
            lateLogLabel.ForeColor = footerColor;
            plotFooter.ForeColor = footerColor;
            footer.Controls.Add(orderLogLabel);
            footer.Controls.Add(recordSummaryLabel);
            footer.Controls.Add(statsLabel);
            footer.Controls.Add(historyLabel);
            footer.Controls.Add(lateLogLabel);
            footer.Controls.Add(plotFooter);
            foreach (Label label in footer.Controls)
                label.AutoEllipsis = true;
            BuildDetailsActions(footer);

            cardFlow = new BufferedCardFlow();
            dragIndicator = new CardDragIndicator { Name = "cardDropIndicator", Visible = false, TabStop = false };
            box.Controls.Add(dragIndicator);
            cardFlow.SizeChanged += delegate { CancelCardDrag(); StopCardAnimation(); };
            Disposed += delegate { StopCardAnimation(); };
            cardFlow.Name = "cardFlow";
            cardFlow.Dock = DockStyle.Fill;
            cardFlow.FlowDirection = FlowDirection.TopDown;
            cardFlow.WrapContents = false;
            cardFlow.AutoScroll = true;
            cardFlow.Padding = new Padding(Px(3), Px(3), Px(3), 0);
            cardFlow.BackColor = Color.White;

            if (session.Cards.Count == 0)
            {
                emptyHint = new Label();
                emptyHint.Name = "emptyHint";
                emptyHint.AutoSize = false;
                emptyHint.Size = new Size(980, 38);
                emptyHint.Margin = new Padding(4, 8, 4, 4);
                emptyHint.Text = session.Scope != null && session.Scope.LibraryLoaded
                    ? "正在检查 DMC 资源。也可在下方输入资源名称，点击“打开核对”。"
                    : "请先通过现场验收菜单 1 检查采集运行库。";
                emptyHint.ForeColor = Color.FromArgb(51, 65, 85);
                cardFlow.Controls.Add(emptyHint);
                if (!session.Simulated)
                {
                    resourceBox = new TextBox();
                    resourceBox.Name = "dmcResource";
                    resourceBox.AccessibleName = "DMC资源名";
                    resourceBox.Text = "Dev1";
                    resourceBox.BorderStyle = BorderStyle.None;
                    var resourceBorder = new Panel { Name = "dmcResourceBorder", Size = new Size(Px(84), Px(30)) };
                    resourceBorder.Controls.Add(resourceBox);
                    resourceBorder.Layout += delegate {
                        resourceBox.SetBounds(Px(6), (resourceBorder.Height-resourceBox.PreferredHeight)/2,
                            resourceBorder.Width-Px(12), resourceBox.PreferredHeight);
                    };
                    resourceBorder.Paint += delegate(object sender, PaintEventArgs e) {
                        e.Graphics.Clear(UiTheme.Current.CanvasBack);
                        using (var pen = new Pen(resourceBox.Focused ? UiTheme.Current.Primary : UiTheme.Current.Border))
                            e.Graphics.DrawRectangle(pen, 0, 0, resourceBorder.Width-1, resourceBorder.Height-1);
                    };
                    resourceBorder.MouseDown += delegate { resourceBox.Focus(); };
                    resourceBox.GotFocus += delegate { resourceBorder.Invalidate(); };
                    resourceBox.LostFocus += delegate { resourceBorder.Invalidate(); };
                    openButton = new ModernButton();
                    openButton.Text = "打开核对";
                    openButton.AutoSize = false;
                    openButton.Click += async delegate { await RegisterDevice(resourceBox.Text); };
                    var bar=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=new Padding(emptyHint.Margin.Left,2,0,4)};
                    batchButton=Command("核对 Dev1~Dev5",async delegate{
                        if (elevationResources.Length == 0) await DetectCards(true);
                        else await DetectCards(false,null,true);
                    });
                    foreach (Control item in new Control[] {resourceBorder, openButton, batchButton}) {
                        if (item is Button) item.Width = TextRenderer.MeasureText(item.Text, UiTheme.Sidebar).Width + Px(12);
                        item.Height = Px(30);
                        item.Margin = new Padding(0, 0, item == batchButton ? 0 : Px(4), 0);
                        bar.Controls.Add(item);
                    }
                    resourceBorder.PerformLayout();
                    cardFlow.Controls.Add(bar);
                }
            }
            else
            {
                for (int i = 0; i < session.Cards.Count; i++)
                {
                    CardRow row = new CardRow(session.Cards[i], UiTheme.Sidebar, this);
                    rows.Add(row);
                    cardFlow.Controls.Add(row);
                }
            }


            box.Controls.Add(cardFlow);
            dragIndicator.BringToFront();
            var sync=syncCards=Command("同步第1卡参数到全部", SyncFirstCardSettings);
            sync.Name="syncCards";box.Controls.Add(sync);
            linkCardEdits = Command("联动同改", ToggleLinkedCardEdits);
            linkCardEdits.Name = "linkCardEdits";
            linkCardEdits.Role = ButtonRole.Toggle;
            linkCardEdits.DimWhenOff = true;
            linkCardEdits.Checked = linkCardEditsPreference;
            box.AccentBorder = linkCardEdits.Checked;
            box.Controls.Add(linkCardEdits);
            toolbarTips.SetToolTip(linkCardEdits, "开启后，修改任意一张卡的量程或触发设置时，自动实时同步到其余兼容板卡 (Ctrl+Shift+L)");
            toolbarTips.SetToolTip(sync, "同步第1卡参数到全部兼容板卡 (Ctrl+Shift+Y)");
            // Leave the one-pixel outline visible beside the fill-docked card list.
            box.Padding = new Padding(1, Px(29), 1, 2);
            EventHandler fitHeader = delegate
            {
                sync.Text = box.Width < Px(420) ? "同步到全部" : "同步第1卡参数到全部";
                int syncWidth = TextRenderer.MeasureText(sync.Text, sync.Font).Width + Px(16);
                int linkWidth = TextRenderer.MeasureText(linkCardEdits.Text, linkCardEdits.Font).Width + Px(16);
                sync.SetBounds(box.ClientSize.Width - Px(8) - syncWidth, Px(2), syncWidth, Px(24));
                linkCardEdits.SetBounds(sync.Left - Px(5) - linkWidth, sync.Top, linkWidth, sync.Height);
            };
            box.SizeChanged += fitHeader;
            box.FontChanged += fitHeader;
            fitHeader(box, EventArgs.Empty);
            workspace.Controls.Add(footer);
            return box;
        }

        sealed partial class CardRow : SectionCard
        {
            readonly MainForm host;
            readonly Font bold;
            readonly CardInfo source;
            readonly string deviceId;
            readonly string slotLabel;
            readonly string resourceName;
            string modelName;
            readonly FlowLayoutPanel top = new FlowLayoutPanel(), bottom = new FlowLayoutPanel();
            readonly Label titleLabel;
            readonly CheckBox participation;
            readonly Label badge;
            readonly Label slotInfo;
            readonly StatusPill status;
            readonly Button dragButton;
            readonly ComboBox rangeBox;
            readonly ComboBox modelBox;
            readonly ComboBox sourceBox;
            readonly ComboBox channelBox;
            readonly NumericUpDown thresholdBox;
            readonly ComboBox edgeBox;
            readonly Label unitLabel;
            int index;
            string baseStatus;
            string runText;
            bool participating = true;
            bool dragArmed;
            bool dragging;
            float dragHighlight;
            bool? dropEdgeBottom;
            Point dragOrigin;

            public string StatusText
            {
                get { return status.Text; }
            }

            public string DeviceId
            {
                get { return deviceId; }
            }

            public string ModelName
            {
                get { return modelName; }
            }

            public int Index
            {
                get { return index; }
            }

            public bool Participating
            {
                get { return participating; }
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && IsDisposed) return;
                if (disposing && !host.Disposing && !host.IsDisposed)
                {
                    host.toolbarTips.SetToolTip(dragButton, null);
                    host.toolbarTips.SetToolTip(participation, null);
                    host.toolbarTips.SetToolTip(slotInfo, null);
                    host.toolbarTips.SetToolTip(status, null);
                }
                base.Dispose(disposing);
                if (disposing) bold.Dispose();
            }

            public void SetParticipationEditable(bool editable)
            {
                if (participation.Enabled != editable)
                {
                    participation.Enabled = editable;
                    UpdateIdentityInk();
                }
            }

            void SetRowBackground(Color color)
            {
                BackColor = color;
                foreach (var band in new[] { top, bottom })
                {
                    band.BackColor = color;
                    // Theme application also colors the layout panels around individual fields.
                    foreach (Control field in band.Controls)
                        if (field is FlowLayoutPanel) field.BackColor = Color.Empty;
                }
            }

            public void UpdateIdentityInk()
            {
                var t = UiTheme.Current;
                Color identity = Participating ? t.TextPrimary : t.TextInactive;
                titleLabel.ForeColor = slotInfo.ForeColor = identity;
                SetRowBackground(Participating ? t.SurfaceBack : t.SubHeaderBack);
                Invalidate();
                participation.ForeColor = participation.Enabled ? identity : t.TextDisabled;
            }

            public CardInfo Source
            {
                get { return source; }
            }

            public CardRow(CardInfo card, Font font, MainForm host)
            {
                this.host = host;
                source = card;
                index = card.Index;
                modelName = card.Model;
                deviceId = card.DeviceId;
                slotLabel = card.SlotLabel;
                resourceName = string.IsNullOrEmpty(card.ResourceName) ? card.DeviceId : card.ResourceName;
                Font = font;
                Height = 76;
                Width = 980;
                Name = "cardRow" + card.Index.ToString();
                AccessibleName = "卡设置第" + card.Index.ToString() + "张卡";
                BackColor = Color.White;
                MouseEnter += delegate {
                    if (!Participating) return;
                    SetRowBackground(UiTheme.Current.SubHeaderBack);
                };
                MouseLeave += delegate { UpdateIdentityInk(); };
                BorderStyle = BorderStyle.None;
                Padding = new Padding(host.Px(3));
                Margin = new Padding(0, 0, 0, host.Px(5));

                bold = (Font)UiTheme.CardTitle.Clone();

                top.FlowDirection = FlowDirection.LeftToRight;
                top.WrapContents = true;
                dragButton = new ModernButton();
                dragButton.Name = "dragHandle";
                dragButton.Text = "⋮⋮";
                dragButton.Size = new Size(host.Px(24), host.Px(24));
                dragButton.Margin = new Padding(0, 2, 3, 0);
                dragButton.Cursor = Cursors.SizeNS;
                dragButton.TabStop = false;
                host.toolbarTips.SetToolTip(dragButton, "按住并上下拖动，调整这张采集卡的排列位置。");
                dragButton.MouseDown += OnDragMouseDown;
                dragButton.MouseMove += OnDragMouseMove;
                dragButton.MouseUp += OnDragMouseUp;
                dragButton.MouseCaptureChanged += delegate {
                    if (!dragButton.Capture && dragArmed) host.CancelCardDrag();
                    if (!dragButton.Capture) dragArmed = dragging = false;
                };
                top.Controls.Add(dragButton);
                titleLabel = MakeText("第" + index.ToString() + "张卡", bold, Color.FromArgb(15, 23, 42));
                top.Controls.Add(titleLabel);
                participation = new ChannelPillCheckBox
                {
                    Name = "participateCard" + index, Text = "参与采集", AccessibleName = titleLabel.Text + "参与采集",
                    AutoSize = true, Checked = true, Margin = new Padding(0, host.Px(1), host.Px(3), 0)
                };
                host.toolbarTips.SetToolTip(participation, "单击切换本轮是否采集这张卡。关闭后保留卡号和已有波形。");
                participation.CheckedChanged += OnParticipationChanged;
                top.Controls.Add(participation);
                badge = MakeText(host.session.Simulated ? "模拟" : "硬件", bold, Color.FromArgb(29, 78, 216));
                badge.Visible = false;
                top.Controls.Add(badge);
                modelBox = new ThemedComboBox();
                modelBox.DropDownStyle = ComboBoxStyle.DropDownList;
                modelBox.Width = host.Px(116);
                modelBox.Margin = new Padding(0, 2, 3, 0);
                modelBox.Name = "model" + card.Index.ToString();
                modelBox.Items.Add("待现场核对");
                modelBox.Items.Add("PXIe8586");
                modelBox.Items.Add("PXIe8586-D0");
                int modelIndex = modelBox.Items.IndexOf(modelName);
                modelBox.SelectedIndex = modelIndex >= 0 ? modelIndex : 0;
                modelBox.SelectedIndexChanged += OnModelChanged;
                AddField(top, MakeText("型号", font, Color.FromArgb(51, 65, 85)), modelBox);
                UiTheme.BindField(modelBox, modelBox.Parent.Controls[0]);
                if(slotLabel!=deviceId && !host.session.Simulated)top.Controls.Add(MakeText(deviceId, font, Color.FromArgb(51, 65, 85)));
                slotInfo = host.session.Simulated ? MakeText(slotLabel == deviceId ? "资源 " + deviceId : slotLabel, font, Color.FromArgb(51, 65, 85)) : new StatusPill { Text = "待核槽 · " + resourceName, Cursor = Cursors.Hand };
                if (!host.session.Simulated) slotInfo.Click += delegate { EditPanelSlot(); };
                slotInfo.AutoSize = false;
                slotInfo.AutoEllipsis = true;
                host.toolbarTips.SetToolTip(slotInfo, slotInfo.Text);
                top.Controls.Add(slotInfo);
                status = new StatusPill { Text = host.session.Simulated ? "模拟" : "待采集", Margin = Padding.Empty };
                status.TextChanged += delegate {
                    string compact = status.Text.Replace("模拟 · ", "").Replace("硬件 · ", "")
                        .Replace("从卡，接收主卡转发触发", "从卡").Replace(" · 数字 PFI（端子待核实）", " · PFI").Replace(" · 软件触发", " · 软触发");
                    int reason = compact.IndexOf("失败：", StringComparison.Ordinal);
                    status.CompactText = reason < 0 ? compact : compact.Substring(0, reason + 2);
                    host.toolbarTips.SetToolTip(status, status.Text);
                    int oldHeight = Height;
                    FitWidth(Width);
                    if (Height != oldHeight && host.cardsPanel != null) host.LayoutWorkBody();
                };
                top.Controls.Add(status);


                bottom.FlowDirection = FlowDirection.LeftToRight;
                bottom.WrapContents = true;
                rangeBox = new ThemedComboBox();
                rangeBox.DropDownStyle = ComboBoxStyle.DropDownList;
                rangeBox.Width = host.Px(63);
                rangeBox.Margin = new Padding(0, 1, 2, 0);
                for (int i = 0; i < card.Ranges.Length; i++)
                {
                    rangeBox.Items.Add(card.Ranges[i]);
                }
                if (rangeBox.Items.Count > 0)
                {
                    rangeBox.SelectedIndex = 0;
                }

                sourceBox = new ThemedComboBox();
                sourceBox.DropDownStyle = ComboBoxStyle.DropDownList;
                sourceBox.Width = host.Px(82);
                sourceBox.Margin = new Padding(0, 1, 2, 0);
                sourceBox.Items.Add("模拟边沿");
                sourceBox.Items.Add("数字 PFI");
                sourceBox.Items.Add("软件触发");
                sourceBox.SelectedIndex = 0;

                channelBox = new ThemedComboBox();
                channelBox.DropDownStyle = ComboBoxStyle.DropDownList;
                channelBox.Width = host.Px(52);
                channelBox.Margin = new Padding(0, 1, 2, 0);
                for (int i = 0; i < 8; i++)
                {
                    channelBox.Items.Add("CH" + i.ToString());
                }
                channelBox.SelectedIndex = 0;

                thresholdBox = new ThemedNumericUpDown();
                thresholdBox.Minimum = -1000000m;
                thresholdBox.Maximum = 1000000m;
                thresholdBox.DecimalPlaces = 1;
                thresholdBox.Increment = 100m;
                thresholdBox.Value = 0m;
                thresholdBox.Width = host.Px(75);
                thresholdBox.Margin = new Padding(0, 2, 4, 0);
                unitLabel = MakeText("mV", font, Color.FromArgb(15, 23, 42));

                edgeBox = new ThemedComboBox();
                edgeBox.DropDownStyle = ComboBoxStyle.DropDownList;
                edgeBox.Width = host.Px(64);
                edgeBox.Margin = new Padding(0, 2, 0, 0);
                edgeBox.Items.Add("上升沿");
                edgeBox.Items.Add("下降沿");
                edgeBox.SelectedIndex = 0;

                AddField(bottom, MakeText("量程", font, Color.FromArgb(51, 65, 85)), rangeBox);
                AddField(bottom, MakeText("通道", font, Color.FromArgb(51, 65, 85)), channelBox);
                AddField(bottom, MakeText("边沿", font, Color.FromArgb(51, 65, 85)), edgeBox);
                AddField(bottom, MakeText("触发", font, Color.FromArgb(51, 65, 85)), sourceBox);
                AddField(bottom, MakeText("阈值", font, Color.FromArgb(51, 65, 85)), thresholdBox, unitLabel);
                foreach (Control item in top.Controls)
                {
                    item.Anchor = AnchorStyles.Left;
                    item.Margin = new Padding(0, 0, item.Margin.Right, 0);
                }
                foreach (Control item in modelBox.Parent.Controls)
                {
                    item.Margin = new Padding(0, 0, item.Margin.Right, 0);
                }
                foreach (FlowLayoutPanel pair in bottom.Controls)
                {
                    pair.Anchor = AnchorStyles.Left;
                    pair.Margin = new Padding(0, 0, host.Px(1), 0);
                    Control caption = pair.Controls[0];
                    Control editor = pair.Controls[1];
                    foreach (Control item in pair.Controls)
                    {
                        item.Margin = new Padding(0, 0, item == caption ? host.Px(1) : 0, 0);
                    }
                    UiTheme.BindField(editor, caption);
                }
                UiTheme.BindField(thresholdBox, unitLabel);

                Controls.Add(bottom);
                Controls.Add(top);
                rangeBox.SelectedIndexChanged += delegate
                {
                    // Rebuilding this card's range list after a model change sets a local default.
                    if (modelName == modelBox.Text) host.OnCardEdit(this, CardField.Range);
                };
                sourceBox.SelectedIndexChanged += delegate
                {
                    RefreshTriggerEditors();
                    host.OnCardEdit(this, CardField.Source);
                };
                channelBox.SelectedIndexChanged += delegate { host.OnCardEdit(this, CardField.Channel); };
                edgeBox.SelectedIndexChanged += delegate { host.OnCardEdit(this, CardField.Edge); };
                thresholdBox.ValueChanged += delegate { host.OnCardEdit(this, CardField.Threshold); };
                InstallCardMenu();
            }

            public Control Editor(CardField field)
            {
                switch (field)
                {
                    case CardField.Range: return rangeBox;
                    case CardField.Source: return sourceBox;
                    case CardField.Channel: return channelBox;
                    case CardField.Edge: return edgeBox;
                    case CardField.Threshold: return thresholdBox;
                    default: throw new ArgumentOutOfRangeException("field");
                }
            }

            public void ConfirmModel(string model){if(modelBox.Items.Contains(model))modelBox.SelectedItem=model;}
            public bool CopyFrom(CardRow first)
            {
                bool compatible=rangeBox.Items.Contains(first.rangeBox.Text);
                if(!compatible)return false;
                rangeBox.SelectedItem=first.rangeBox.Text;
                sourceBox.SelectedIndex=first.sourceBox.SelectedIndex;channelBox.SelectedIndex=first.channelBox.SelectedIndex;
                thresholdBox.Value=first.thresholdBox.Value;edgeBox.SelectedIndex=first.edgeBox.SelectedIndex;
                return compatible;
            }
            public void FitWidth(int width)
            {
                // Native DropDownList windows dictate their own height. Give each caption
                // that same line box so FlowLayout never centers a fictitious smaller editor.
                Font = width >= host.Px(960) ? UiTheme.Body : UiTheme.Sidebar;
                SizeEditorCaption((Label)modelBox.Parent.Controls[0]);
                foreach (Control pair in bottom.Controls) SizeEditorCaption((Label)pair.Controls[0]);
                SizeEditorCaption(unitLabel);
                bool single = width >= host.Px(960);
                int spareWidth = Math.Max(0, width - host.Px(960));
                int inset = Math.Min(host.Px(5), spareWidth / 30);
                int groupGap = host.Px(8) + Math.Min(host.Px(20), spareWidth / 10);
                int inner = Math.Max(1, width - Padding.Horizontal - 2 * inset);
                participation.Text = single && width < host.Px(1080) ? "参与" : "参与采集";
                // On a full settings page distribute the spare space between field groups.
                // All cards use the same columns, irrespective of their current status.
                int fieldGap = single ? Math.Min(host.Px(22), host.Px(1) + spareWidth / 10) : host.Px(1);
                foreach (Control pair in bottom.Controls)
                {
                    int right = pair == bottom.Controls[bottom.Controls.Count - 1] ? 0 : fieldGap;
                    if (pair.Margin.Right != right) pair.Margin = new Padding(0, 0, right, 0);
                }
                thresholdBox.Width = host.Px(75) + Math.Min(host.Px(30), spareWidth / 6);
                int editorWidth = single ? bottom.GetPreferredSize(Size.Empty).Width : inner;
                int infoWidth = single ? Math.Max(1, inner - editorWidth - groupGap) : inner;
                // Identity and settings keep their tab/drag controls in both layouts.
                // Reserve a single line for the state, including unusually long driver errors.
                int slotOrder = single ? top.Controls.Count - 2 : top.Controls.GetChildIndex(participation) + 1;
                if (top.Controls.GetChildIndex(slotInfo) != slotOrder) top.Controls.SetChildIndex(slotInfo, slotOrder);
                if (top.GetFlowBreak(slotInfo) == single) top.SetFlowBreak(slotInfo, !single);
                int fixedWidth = 0, beforeSlot = 0;
                for (int i = 0; i < top.Controls.Count; i++)
                {
                    Control item = top.Controls[i];
                    if (item == badge || item == status || item == slotInfo) continue;
                    int extent = item.Width + item.Margin.Horizontal;
                    fixedWidth += extent;
                    if (i < slotOrder) beforeSlot += extent;
                }
                int maxSlot = infoWidth - slotInfo.Margin.Horizontal - (single ? fixedWidth + host.Px(62) : beforeSlot);
                Size slotSize = slotInfo.PreferredSize;
                slotInfo.Size = new Size(Math.Max(1, Math.Min(maxSlot, slotSize.Width)), slotSize.Height);
                int remaining = single ? infoWidth - fixedWidth - slotInfo.Width - slotInfo.Margin.Horizontal :
                    infoWidth - (fixedWidth - beforeSlot);
                Size preferred = status.GetPreferredSize(Size.Empty);
                status.Size = new Size(Math.Max(1, Math.Min(remaining, preferred.Width)), preferred.Height);
                int topHeight = FlowHeight(top, infoWidth);
                int bottomHeight = FlowHeight(bottom, editorWidth);
                int bandHeight = Math.Max(topHeight, bottomHeight);
                top.SetBounds(Padding.Left + inset, Padding.Top + (single ? (bandHeight - topHeight) / 2 : 0), infoWidth, topHeight);
                bottom.SetBounds(single ? top.Right + groupGap : Padding.Left,
                    single ? Padding.Top + (bandHeight - bottomHeight) / 2 : top.Bottom, editorWidth, bottomHeight);
                Size = new Size(width, Math.Max(top.Bottom, bottom.Bottom) + Padding.Bottom);
            }

            void SizeEditorCaption(Label label)
            {
                label.AutoSize = false;
                label.TextAlign = ContentAlignment.MiddleLeft;
                label.Size = new Size(label.GetPreferredSize(Size.Empty).Width, modelBox.Height);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (dragHighlight > 0)
                {
                    var primary = UiTheme.Current.Primary;
                    using (var tint = new SolidBrush(Color.FromArgb((int)(42 * dragHighlight), primary)))
                        e.Graphics.FillRectangle(tint, ClientRectangle);
                    using (var pen = new Pen(Color.FromArgb((int)(220 * dragHighlight), primary), host.Px(2)))
                        e.Graphics.DrawRectangle(pen, 1, 1, Math.Max(0, Width - 3), Math.Max(0, Height - 3));
                }
                if (dropEdgeBottom.HasValue)
                {
                    int line = host.Px(2);
                    int edge = dropEdgeBottom.Value ? ClientSize.Height - line - 1 : 1;
                    using (var accent = new SolidBrush(UiTheme.Current.Primary))
                    {
                        e.Graphics.FillRectangle(accent, 1, edge, Math.Max(0, Width - 2), line);
                        int arrow = dropEdgeBottom.Value ? edge - host.Px(5) : edge + host.Px(6);
                        e.Graphics.FillPolygon(accent, new[] { new Point(1, edge), new Point(host.Px(10), edge), new Point(1, arrow) });
                        e.Graphics.FillPolygon(accent, new[] { new Point(Width - 1, edge), new Point(Width - host.Px(10), edge), new Point(Width - 1, arrow) });
                    }
                }
                if (bottom.Left <= top.Right) return;
                int x = top.Right + (bottom.Left - top.Right) / 2;
                int inset = host.Px(6);
                using (var pen = new Pen(UiTheme.Current.Divider))
                    e.Graphics.DrawLine(pen, x, inset, x, ClientSize.Height - inset - 1);
            }

            public void SetIndex(int value)
            {
                index = value;
                titleLabel.Text = "第" + value.ToString() + "张卡";
                participation.Name = "participateCard" + value;
                participation.AccessibleName = titleLabel.Text + "参与采集";
                source.Index = value;
            }

            public string SlotDescription()
            {
                string slot = source.PhysicalSlot == 0 ? "槽位待核对" : "第" + source.PhysicalSlot + "槽"
                    + (source.ManualSlot ? "（人工核对）" : "（总线上报）");
                return slot + "  ·  第" + source.Index + "张卡  ·  " + resourceName + "  ·  " + modelName +
                    (slotNotice.Length == 0 ? "" : "  ·  " + slotNotice);
            }

            int previousSlot;
            string slotNotice = "";
            string SlotBinding = "";

            public void ResetSlotCheck()
            {
                previousSlot = 0;
                slotNotice = SlotBinding = "";
                ShowPhysicalSlot(0, false);
            }

            public void RequireSlotCheck(string reason)
            {
                slotNotice = reason + (previousSlot > 0 ? "（上次登记：第" + previousSlot + "槽）" : "");
                ShowPhysicalSlot(0, false);
            }

            void RefreshSlotBinding(List<SlotEvidence> devices)
            {
                string versions;
                host.driverVersions.TryGetValue(resourceName, out versions);
                SlotBinding = devices == null ? "" : SlotEvidence.Fingerprint(devices, resourceName, modelName, versions);
            }

            public void CheckSavedSlot(List<SlotEvidence> devices)
            {
                ResetSlotCheck();
                RefreshSlotBinding(devices);
                string legacy = SlotEvidence.Binding(devices, resourceName);
                string saved = "";
                if (host.RememberAcquisition)
                {
                    try { previousSlot = host.panelSlots.Read(resourceName, out saved); }
                    catch (System.IO.IOException) { RequireSlotCheck("无法读取槽位登记"); return; }
                    catch (System.IO.InvalidDataException) { RequireSlotCheck("槽位登记损坏"); return; }
                    catch (UnauthorizedAccessException) { RequireSlotCheck("无权读取槽位登记"); return; }
                }
                if (previousSlot == 0) { ShowPhysicalSlot(SlotEvidence.Resolve(devices, resourceName), false); return; }
                if (saved.Length == 0 || SlotBinding.Length == 0) { RequireSlotCheck("身份或安装位置未能验证"); return; }
                if (SlotBinding != saved && (legacy.Length == 0 || saved != legacy)) { RequireSlotCheck("板卡、机箱拓扑或驱动/固件已变化"); return; }
                if (saved == legacy && legacy.Length != 0)
                {
                    try { host.panelSlots.Save(resourceName, previousSlot, SlotBinding); }
                    catch (System.IO.IOException)
                    { RequireSlotCheck("无法升级旧登记"); return; }
                    catch (UnauthorizedAccessException) { RequireSlotCheck("无权升级旧登记"); return; }
                }
                slotNotice = SlotBinding.StartsWith("topo:", StringComparison.Ordinal) ? "已校验同机箱拓扑与固件，恢复上次登记（不证明板卡序列身份）" : "已核对同卡同位置，恢复上次登记";
                ShowPhysicalSlot(previousSlot, true);
            }

            public void ShowPhysicalSlot(int number, bool manual)
            {
                source.PhysicalSlot = number;
                source.ManualSlot = manual;
                slotInfo.Text = (number > 0 ? "槽" + number : "待核槽") + " · " + resourceName;
                host.toolbarTips.SetToolTip(slotInfo, SlotDescription() + "\n点击核对、修改或清除面板槽号。");
                FitWidth(Width);
            }

            void OnParticipationChanged(object sender, EventArgs e)
            {
                if (participation.Checked == participating) return;
                if (host.AcquisitionSettingsLocked || host.detectingCards)
                {
                    participation.Checked = participating;
                    return;
                }
                participating = participation.Checked;
                UpdateIdentityInk();
                if (!host.batchingParticipation) host.RebuildTargetCombo(host.SelectedDeviceId());
            }

            void OnDragMouseDown(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left)
                {
                    return;
                }
                dragArmed = true;
                dragging = false;
                dragOrigin = dragButton.PointToScreen(e.Location);
                dragButton.Capture = true;
            }

            void OnDragMouseMove(object sender, MouseEventArgs e)
            {
                if (!dragArmed)
                {
                    return;
                }
                Point now = dragButton.PointToScreen(e.Location);
                if (!dragging && Math.Abs(now.Y - dragOrigin.Y) < 4)
                {
                    return;
                }
                if (!dragging) dragging = host.BeginCardDrag(this);
                if (dragging) host.UpdateCardDrag(now);
            }

            void OnDragMouseUp(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (dragging) host.EndCardDrag(true);
                ReleaseCardDragCapture();
            }

            internal void ReleaseCardDragCapture()
            {
                dragArmed = dragging = false;
                if (dragButton.Capture) dragButton.Capture = false;
            }

            internal void SetDropEdge(bool? bottomEdge)
            {
                dropEdgeBottom = bottomEdge;
                Invalidate();
            }

            internal void SetDragHighlight(float strength)
            {
                dragHighlight = strength;
                Invalidate();
            }

            public void ApplyMode(int mode, int selectedIndex)
            {
                string prefix = host.session.Simulated ? "模拟 · " : "硬件 · ";
                bool selected = (index - 1) == selectedIndex;
                if (!Participating)
                {
                    SetEditors(false, false);
                    baseStatus = prefix + "本轮不采集";
                }
                else if (mode == 1)
                {
                    SetEditors(selected, selected);
                    baseStatus = selected ? prefix + "本轮目标卡" : prefix + "本轮不采集";
                }
                else if (mode == 2)
                {
                    if (selected)
                    {
                        SetEditors(true, true);
                        baseStatus = prefix + "主卡";
                    }
                    else
                    {
                        SetEditors(true, false);
                        baseStatus = prefix + "从卡，接收主卡转发触发";
                    }
                }
                else
                {
                    SetEditors(true, true);
                    baseStatus = prefix + "独立触发";
                }
                RefreshTriggerEditors();
            }

            void SetEditors(bool rangeOn, bool triggerOn)
            {
                bool editable = !host.AcquisitionSettingsLocked;
                modelBox.Enabled = dragButton.Enabled = editable;
                rangeBox.Enabled = editable && rangeOn;
                sourceBox.Enabled = editable && triggerOn;
            }

            void OnModelChanged(object sender, EventArgs e)
            {
                string chosen = modelBox.Text;
                if (string.IsNullOrEmpty(chosen) || chosen == modelName)
                {
                    return;
                }
                source.Model = chosen;
                host.stationMatches.Remove(source.ResourceName);
                rangeBox.Items.Clear();
                string[] ranges = source.Ranges;
                for (int i = 0; i < ranges.Length; i++)
                {
                    rangeBox.Items.Add(ranges[i]);
                }
                if (rangeBox.Items.Count > 0)
                {
                    rangeBox.SelectedIndex = 0;
                }
                modelName = chosen;
                host.RebuildTargetCombo(host.SelectedDeviceId());
                host.ApplyPendingCards();
                if (!host.session.Simulated)
                {
                    // Discovery checks all rows after assigning the new driver/firmware values.
                    if (!host.detectingCards && source.DiscoveryIssue == null)
                    {
                        var devices = host.session.Probe == null ? null : host.session.Probe.SlotDevices;
                        if (source.PhysicalSlot > 0 || devices == null)
                            RefreshSlotBinding(devices);
                        else
                        {
                            CheckSavedSlot(devices);
                            if (source.PhysicalSlot > 0 && host.rows.Any(r => r != this && r.Source.PhysicalSlot == source.PhysicalSlot))
                                RequireSlotCheck("槽号与其他卡冲突");
                        }
                    }
                    host.RefreshDeviceSummary();
                    host.actionNote.Text = source.ResourceName + " 型号：" + chosen + "。" + host.ModelHint();
                }
                host.UpdateActionButtons();
            }

            void RefreshTriggerEditors()
            {
                bool digital = sourceBox.SelectedIndex == 1;
                bool software = sourceBox.SelectedIndex == 2;
                bool analogEditors = sourceBox.Enabled && !digital && !software;
                channelBox.Enabled = analogEditors;
                thresholdBox.Enabled = analogEditors;
                unitLabel.Enabled = analogEditors;
                edgeBox.Enabled = sourceBox.Enabled && !software;
                if (baseStatus == null)
                {
                    baseStatus = host.session.Simulated ? "模拟" : "硬件";
                }
                if (runText != null && Participating)
                {
                    status.Text = runText;
                    return;
                }
                if (sourceBox.Enabled && digital)
                    status.Text = baseStatus + " · 数字 PFI（端子待核实）";
                else if (sourceBox.Enabled && software)
                    status.Text = baseStatus + " · 软件触发";
                else
                    status.Text = baseStatus;
            }

            public void SetRunText(string text)
            {
                runText = text;
                status.Text = Participating ? text : baseStatus;
            }

            public FrozenCard CaptureCard()
            {
                FrozenCard card = new FrozenCard();
                card.Index = index;
                card.DeviceId = deviceId;
                card.Model = modelName;
                card.SlotLabel = !host.session.Simulated && source.PhysicalSlot > 0 ? "槽" + source.PhysicalSlot + " · " + resourceName : slotLabel;
                card.ResourceName = resourceName;
                card.Range = rangeBox.Text;
                card.Trigger = sourceBox.Text;
                card.Channel = channelBox.SelectedIndex;
                card.ThresholdMillivolts = (double)thresholdBox.Value;
                card.Edge = edgeBox.Text;
                return card;
            }

            public string ReportText()
            {
                return index.ToString(CultureInfo.InvariantCulture)
                    + "|" + modelName
                    + "|" + deviceId
                    + "|" + slotLabel
                    + "|" + badge.Text
                    + "|" + status.Text
                    + "|" + JoinCombo(rangeBox)
                    + "|" + JoinCombo(sourceBox)
                    + "|" + unitLabel.Text;
            }

            static string JoinCombo(ComboBox combo)
            {
                StringBuilder builder = new StringBuilder();
                for (int i = 0; i < combo.Items.Count; i++)
                {
                    if (i > 0)
                    {
                        builder.Append("/");
                    }
                    builder.Append(combo.Items[i].ToString());
                }
                return builder.ToString();
            }

            static Label MakeText(string text, Font font, Color color)
            {
                Label label = new FieldLabel();
                label.Text = text;
                label.Font = font;
                label.ForeColor = color;
                label.AutoSize = true;
                label.Margin = new Padding(0, 3, 2, 0);
                return label;
            }
        }
    }
}
