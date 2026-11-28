using System;
using System.Drawing;
using System.Windows.Forms;

namespace ArtCapture
{
    enum ThemeMode
    {
        Light,
        Dark
    }

    sealed class UiTheme
    {
        public static readonly UiTheme Light = new UiTheme(false), Dark = new UiTheme(true);
        public static UiTheme Current = Light;
        public static event Action ThemeChanged;
        public readonly bool IsDark;
        public readonly Color AppBack, ToolbarBack, SurfaceBack, SubHeaderBack, CanvasBack, Border, Divider, TextPrimary, TextSecondary, TextMuted, Primary, Hover, Danger, DangerSoft, Success, SuccessSoft, Info, InfoSoft, Warning, WarningSoft, GridMajor, GridZero, TriggerLine, Crosshair, HudBack, HudBorder;
        public readonly Color[] Channels;
        public readonly Color TextInactive, TextDisabled;
        public static readonly Font Mono = CreateReadoutFont();
        public static readonly Font Sidebar = new Font("Microsoft YaHei UI", 9.5f);
        public static readonly Font SidebarHint = new Font("Microsoft YaHei UI", 9f);
        public static readonly Font Heading = new Font("Microsoft YaHei UI", 11.5f, FontStyle.Bold, GraphicsUnit.Point);
        public static readonly Font Toolbar = new Font("Microsoft YaHei UI",10.5f), Body = Toolbar,
            CardTitle = new Font(Toolbar, FontStyle.Bold), WaveTitle = CardTitle, ToolSmall = Sidebar,
            Hint = SidebarHint, MonoLarge = new Font("Consolas",10.5f), MonoCompact = new Font("Consolas",9.5f);
        static Font CreateReadoutFont()
        {
            Font font = new Font("Consolas", 10f);
            if (string.Equals(font.Name, "Consolas", StringComparison.OrdinalIgnoreCase)) return font;
            font.Dispose();
            return new Font("Microsoft YaHei UI", 9.5f);
        }
        UiTheme(bool dark)
        {
            IsDark = dark;
            AppBack = C(0xF1F5F9, 0x0B1120);
            ToolbarBack = C(0xffffff, 0x111827);
            SurfaceBack = C(0xffffff, 0x131C2E);
            SubHeaderBack = C(0xF8FAFC, 0x172236);
            CanvasBack = C(0xffffff, 0x0D1526);
            Border = C(0xDCE3EE, 0x24324A);
            Divider = C(0xE6ECF4, 0x1F2C42);
            TextPrimary = C(0x0F172A, 0xF1F5F9);
            TextSecondary = C(0x475569, 0x94A3B8);
            TextMuted = C(0x64748B, 0x64748B);
            TextInactive = C(0x535B64, 0xA8B0BA);
            TextDisabled = C(0x696F76, 0x939BA5);
            Primary = C(0x2563EB, 0x3B82F6);
            Hover = C(0x1D4ED8, 0x2563EB);
            Danger = C(0xDC2626, 0xF87171);
            DangerSoft = C(0xFEF2F2, 0x3B1820);
            Success = C(0x16A34A, 0x4ADE80);
            SuccessSoft = C(0xDCFCE7, 0x133223);
            Info = C(0x2563EB, 0x60A5FA);
            InfoSoft = C(0xDBEAFE, 0x172A4A);
            Warning = C(0xD97706, 0xFBBF24);
            WarningSoft = C(0xFEF3C7, 0x382A12);
            GridMajor = C(0xE2E8F0, 0x1E2D45);
            GridZero = C(0x94A3B8, 0x475569);
            TriggerLine = Color.FromArgb(dark ? 190 : 170, C(0xEA580C, 0xFB923C));
            Crosshair = Color.FromArgb(dark ? 165 : 150, C(0x334155, 0xCBD5E1));
            HudBack = Color.FromArgb(238, C(0xffffff, 0x0F172A));
            HudBorder = C(0xCBD5E1, 0x334155);
            Channels = new[]
            {
                C(0x2563EB, 0x38BDF8),
                C(0xDC2626, 0xFB7185),
                C(0x16A34A, 0x4ADE80),
                C(0xD97706, 0xFBBF24),
                C(0x7C3AED, 0xA78BFA),
                C(0x0891B2, 0x2DD4BF),
                C(0xDB2777, 0xF472B6),
                C(0x475569, 0xCBD5E1)
            };
        }

        Color C(int light, int dark)
        {
            return Color.FromArgb(unchecked((int)0xff000000) | (IsDark ? dark : light));
        }

        public static void Select(ThemeMode mode)
        {
            Current = mode == ThemeMode.Dark ? Dark : Light;
            if (ThemeChanged != null)
                ThemeChanged();
        }

        public static void Apply(Control root)
        {
            var t = Current;
            root.ForeColor = root.Enabled ? t.TextPrimary : t.TextDisabled;
            if (root is Form || root.Name == "workspace")
                root.BackColor = t.AppBack;
            else if (root is ComboBox || root is TextBox || root is NumericUpDown)
                root.BackColor = t.CanvasBack;
            else if (root is SectionCard || root is WaveFrame)
                root.BackColor = t.SurfaceBack;
            else if (root.Name == "toolbar" || root.Name == "compareBar")
                root.BackColor = t.ToolbarBack;
            else if(root.Name=="waveStats"){root.BackColor=t.InfoSoft;root.ForeColor=t.TextPrimary;}
            else if (root.Name == "waveHeading")
                root.BackColor = t.SubHeaderBack;
            else if (root.Name.StartsWith("compareDivider", StringComparison.Ordinal))
                root.BackColor = t.Divider;
            else if (root is Panel)
                root.BackColor = root.Parent == null ? t.SurfaceBack : root.Parent.BackColor;
            foreach (Control child in root.Controls)
                Apply(child);
            root.Invalidate();
        }

        public static void BindField(Control editor, params Control[] labels)
        {
            EventHandler changed = delegate
            {
                var ink = editor.Enabled ? Current.TextPrimary : Current.TextDisabled;
                editor.ForeColor = ink;
                foreach (Control label in labels)
                {
                    label.Enabled = editor.Enabled;
                    label.ForeColor = ink;
                }
            };
            editor.EnabledChanged += changed;
            changed(editor, EventArgs.Empty);
        }
    }
}
