using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace ArtCapture
{
    sealed partial class MainForm
    {
        void DragCard(CardRow row, Point screenPoint)
        {
            if (rows.Count < 2 || AcquisitionSettingsLocked)
            {
                return;
            }
            int from = rows.IndexOf(row);
            if (from < 0)
            {
                return;
            }
            Point local = cardFlow.PointToClient(screenPoint);
            int to = IndexUnderPointer(local.Y);
            if (to == from)
            {
                return;
            }
            CancelCardDrag();
            StopCardAnimation();
            CommitCardOrder(row, from, to);
        }

        void CommitCardOrder(CardRow row, int from, int to)
        {
            string keepId = SelectedDeviceId();
            cardFlow.SuspendLayout();
            try
            {
                rows.RemoveAt(from);
                rows.Insert(to, row);
                cardFlow.Controls.SetChildIndex(row, to);
                presetCardOrder = rows.Select(item => item.DeviceId).Concat(presetCardOrder)
                    .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
                RefreshCardOrder(keepId);
            }
            finally { cardFlow.ResumeLayout(true); }
        }

        sealed class BufferedCardFlow : FlowLayoutPanel
        {
            internal BufferedCardFlow()
            {
                DoubleBuffered = true;
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint, true);
            }
        }

        sealed class CardDragIndicator : Control
        {
            internal CardDragIndicator() { DoubleBuffered = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                var theme = UiTheme.Current;
                e.Graphics.Clear(Parent.BackColor);
                var badge = ClientRectangle;
                Rounded.Box(e.Graphics, badge, Math.Max(4, Height / 3), theme.Primary, theme.Primary);
                Rounded.Text(e.Graphics, Text, Font, badge, theme.IsDark ? Color.FromArgb(10, 17, 26) : Color.White);
            }
        }

        CardDragIndicator dragIndicator;
        CardRow draggedCard, landingCard, dropEdgeCard;
        int dragFromIndex, dragTargetIndex;
        int[] dragSlotMids;
        Timer cardAnimation;
        Dictionary<CardRow, int> cardAnimationTargets;

        bool BeginCardDrag(CardRow row)
        {
            if (rows.Count < 2 || AcquisitionSettingsLocked || detectingCards || !rows.Contains(row))
                return false;
            StopCardAnimation();
            CancelCardDrag();
            draggedCard = row;
            dragFromIndex = rows.IndexOf(row);
            dragTargetIndex = -1;
            dragSlotMids = rows.Select(card => card.Top + card.Height / 2).ToArray();
            row.SetDragHighlight(1);
            linkCardEdits.Visible = syncCards.Visible = false;
            ShowCardDropTarget(dragFromIndex);
            return true;
        }

        void UpdateCardDrag(Point screenPoint)
        {
            if (draggedCard == null) return;
            if (AcquisitionSettingsLocked || detectingCards || rows.Count != dragSlotMids.Length)
            {
                CancelCardDrag();
                return;
            }
            int y = cardFlow.PointToClient(screenPoint).Y;
            int target = dragFromIndex;
            int hysteresis = Px(4);
            if (y < dragSlotMids[dragFromIndex])
            {
                for (int i = dragFromIndex - 1; i >= 0; i--)
                    if (y < dragSlotMids[i] + (dragTargetIndex <= i ? hysteresis : -hysteresis)) target = i;
            }
            else
            {
                for (int i = dragFromIndex + 1; i < rows.Count; i++)
                    if (y > dragSlotMids[i] + (dragTargetIndex >= i ? -hysteresis : hysteresis)) target = i;
            }
            if (target != dragTargetIndex) ShowCardDropTarget(target);
        }

        void ShowCardDropTarget(int index)
        {
            dragTargetIndex = index;
            if (dropEdgeCard != null) dropEdgeCard.SetDropEdge(null);
            dropEdgeCard = index == dragFromIndex ? null : rows[index];
            if (dropEdgeCard != null) dropEdgeCard.SetDropEdge(index > dragFromIndex);
            dragIndicator.Text = (index < dragFromIndex ? "↑ 上移至第 " : index > dragFromIndex ? "↓ 下移至第 " : "保持第 ")
                + (index + 1) + " 位";
            dragIndicator.AccessibleName = dragIndicator.Text;
            dragIndicator.SetBounds(Px(72), Px(2), Rounded.TextWidth(dragIndicator) + Px(22), Px(24));
            dragIndicator.Visible = true;
            dragIndicator.BringToFront();
            dragIndicator.Invalidate();
        }

        void CancelCardDrag() { EndCardDrag(false); }

        void EndCardDrag(bool commit)
        {
            if (draggedCard == null) return;
            var row = draggedCard;
            draggedCard = null;
            dragSlotMids = null;
            dragIndicator.Visible = false;
            linkCardEdits.Visible = syncCards.Visible = true;
            if (dropEdgeCard != null) dropEdgeCard.SetDropEdge(null);
            dropEdgeCard = null;
            row.SetDragHighlight(0);
            row.ReleaseCardDragCapture();
            if (!commit || dragTargetIndex == dragFromIndex || AcquisitionSettingsLocked || detectingCards) return;
            var old = rows.ToDictionary(card => card, card => card.Top);
            CommitCardOrder(row, dragFromIndex, dragTargetIndex);
            cardAnimationTargets = rows.ToDictionary(card => card, card => card.Top);
            landingCard = row;
            cardFlow.SuspendLayout();
            foreach (var card in rows) card.Top = old[card];
            var clock = System.Diagnostics.Stopwatch.StartNew();
            cardAnimation = new Timer { Interval = 16 };
            cardAnimation.Tick += delegate {
                double t = clock.Elapsed.TotalMilliseconds / 160;
                if (t >= 1) { StopCardAnimation(); return; }
                double progress = 1 - Math.Pow(1 - t, 3);
                foreach (var item in cardAnimationTargets)
                    if (old[item.Key] != item.Value)
                        item.Key.Top = (int)Math.Round(old[item.Key] + (item.Value - old[item.Key]) * progress);
                row.SetDragHighlight((float)(1 - progress));
            };
            row.SetDragHighlight(1);
            cardAnimation.Start();
        }

        void StopCardAnimation()
        {
            if (cardAnimation == null) return;
            cardAnimation.Dispose();
            cardAnimation = null;
            if (!cardFlow.IsDisposed)
            {
                foreach (var item in cardAnimationTargets)
                    if (!item.Key.IsDisposed) item.Key.Top = item.Value;
                if (!landingCard.IsDisposed) landingCard.SetDragHighlight(0);
                cardFlow.ResumeLayout(true);
            }
            cardAnimationTargets = null;
            landingCard = null;
        }

        void RefreshCardOrder(string keepId)
        {
            session.Cards.Clear();
            for (int i = 0; i < rows.Count; i++)
            {
                rows[i].SetIndex(i + 1);
                session.Cards.Add(rows[i].Source);
            }
            RebuildTargetCombo(keepId);
            ResizeCardRows();
            if (!session.Simulated) RefreshDeviceSummary();
        }

        int IndexUnderPointer(int y)
        {
            for (int i = 0; i < rows.Count; i++)
            {
                int mid = rows[i].Top + (rows[i].Height / 2);
                if (y < mid)
                {
                    return i;
                }
            }
            return rows.Count - 1;
        }

    }
}
