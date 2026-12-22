using System.Runtime.InteropServices;

namespace WinCleaner.App;

/// <summary>A ListView with readable group headings in the dark theme, where Windows draws them dark blue on dark gray.</summary>
internal sealed class ThemedListView : ListView
{
    private const int WmReflectNotify = 0x2000 + 0x004E;
    private const int NmCustomDraw = -12;
    private const int LvcdiGroup = 1;
    private const int CddsPrePaint = 1;
    private const int CddsPostPaint = 2;
    private const int CdrfNotifyPostPaint = 0x10;
    private const int LvmGetGroupRect = 0x1000 + 98;
    private const int LvmGetGroupInfo = 0x1000 + 149;
    private const int LvggrLabel = 2;
    private const int LvgfHeader = 1;
    private const int MaxHeader = 256;

    protected override void WndProc(ref Message m)
    {
        if (Theme.IsDark && m.Msg == WmReflectNotify && Marshal.PtrToStructure<NmHdr>(m.LParam).Code == NmCustomDraw)
        {
            var draw = Marshal.PtrToStructure<NmLvCustomDraw>(m.LParam);
            if (draw.ItemType == LvcdiGroup && draw.Stage is (CddsPrePaint or CddsPostPaint))
            {
                if (draw.Stage == CddsPostPaint) DrawHeading(draw.Hdc, (int)draw.ItemSpec);
                m.Result = draw.Stage == CddsPrePaint ? CdrfNotifyPostPaint : 0;
                return;
            }
        }
        base.WndProc(ref m);
    }

    /// <summary>Draws the heading's text again, over the one Windows drew.</summary>
    private void DrawHeading(IntPtr hdc, int groupId)
    {
        var rect = new Rect { Top = LvggrLabel }; // the message takes the wanted part in Top
        if (SendMessage(Handle, LvmGetGroupRect, groupId, ref rect) == 0) return;

        var buffer = Marshal.AllocHGlobal(MaxHeader * sizeof(char));
        try
        {
            var info = new LvGroup { Size = Marshal.SizeOf<LvGroup>(), Mask = LvgfHeader, Header = buffer, HeaderLength = MaxHeader };
            if (SendMessage(Handle, LvmGetGroupInfo, groupId, ref info) == -1) return;
            using var g = Graphics.FromHdc(hdc);
            var bounds = Rectangle.FromLTRB(rect.Left, rect.Top, rect.Right, rect.Bottom);
            using (var back = new SolidBrush(BackColor)) g.FillRectangle(back, bounds);
            TextRenderer.DrawText(g, Marshal.PtrToStringUni(info.Header), Font, bounds, Color.LightSkyBlue,
                TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NmHdr
    {
        public IntPtr Window;
        public IntPtr Id;
        public int Code;
    }

    /// <summary>NMLVCUSTOMDRAW up to dwItemType.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct NmLvCustomDraw
    {
        public NmHdr Header;
        public int Stage;
        public IntPtr Hdc;
        public Rect Bounds;
        public IntPtr ItemSpec;
        public int ItemState;
        public IntPtr ItemParam;
        public int TextColor, BackColor, SubItem, ItemType;
    }

    /// <summary>LVGROUP.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct LvGroup
    {
        public int Size, Mask;
        public IntPtr Header;
        public int HeaderLength;
        public IntPtr Footer;
        public int FooterLength, GroupId, StateMask, State, Align;
        public IntPtr Subtitle;
        public int SubtitleLength;
        public IntPtr Task;
        public int TaskLength;
        public IntPtr DescriptionTop;
        public int DescriptionTopLength;
        public IntPtr DescriptionBottom;
        public int DescriptionBottomLength, TitleImage, ExtendedImage, FirstItem, ItemCount;
        public IntPtr SubsetTitle;
        public int SubsetTitleLength;
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref Rect lParam);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern nint SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref LvGroup lParam);
}
