using System.Drawing.Drawing2D;

namespace WinCleaner.App;

/// <summary>One page of the main window.</summary>
/// <param name="Title">Name in the navigation panel.</param>
/// <param name="Content">The control that fills the page.</param>
/// <param name="AdminNote">What on this page needs administrator rights, or null when nothing does.</param>
internal sealed record NavPage(string Title, Control Content, string? AdminNote);

/// <summary>
/// The navigation list on the left: pages under category headings. The current page is bold with a colored bar.
/// A purple dot marks pages where some or all items need administrator rights.
/// </summary>
internal sealed class NavTree : TreeView
{
    private readonly bool _elevated;
    private readonly ToolTip _tip = new() { ShowAlways = true };
    private readonly List<TreeNode> _pageNodes = [];
    private TreeNode? _hover;
    private Font? _boldFont;

    public NavTree(bool elevated)
    {
        _elevated = elevated;
        BorderStyle = BorderStyle.None;
        BackColor = SystemColors.Control;
        ForeColor = SystemColors.ControlText;
        FullRowSelect = true;
        ShowLines = false;
        ShowPlusMinus = false;
        ShowRootLines = false;
        HideSelection = false;
        DrawMode = TreeViewDrawMode.OwnerDrawText;
        DoubleBuffered = true;
        AccessibleName = "Pages";
    }

    /// <summary>Raised when another page is selected.</summary>
    public event EventHandler? PageChanged;

    public NavPage? CurrentPage => SelectedNode?.Tag as NavPage;

    public void AddCategory(string title, params NavPage[] pages)
    {
        var category = new TreeNode(title); // no Tag: a heading
        foreach (var page in pages)
        {
            // The dot is only visible, so give screen readers the same information in the node text.
            var node = new TreeNode(page.AdminNote is null ? page.Title : page.Title + " (administrator)") { Tag = page };
            category.Nodes.Add(node);
            _pageNodes.Add(node);
        }
        Nodes.Add(category);
        category.Expand();
    }

    public void SelectFirstPage() => SelectedNode = _pageNodes[0];

    /// <summary>Selects the next or previous page and wraps around at the ends.</summary>
    public void MovePage(int step)
    {
        int index = SelectedNode is null ? 0 : _pageNodes.IndexOf(SelectedNode);
        SelectedNode = _pageNodes[(index + step + _pageNodes.Count) % _pageNodes.Count];
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        SetRowSize();
    }

    protected override void OnDpiChangedAfterParent(EventArgs e)
    {
        base.OnDpiChangedAfterParent(e);
        SetRowSize();
    }

    private void SetRowSize()
    {
        ItemHeight = LogicalToDeviceUnits(30) & ~1; // an odd height makes WinForms create the handle again
        Indent = LogicalToDeviceUnits(20);
    }

    protected override void OnBeforeCollapse(TreeViewCancelEventArgs e)
    {
        e.Cancel = true;
        base.OnBeforeCollapse(e);
    }

    protected override void OnBeforeSelect(TreeViewCancelEventArgs e)
    {
        if (e.Node?.Tag is not NavPage) e.Cancel = true; // headings can't be selected
        base.OnBeforeSelect(e);
    }

    protected override void OnAfterSelect(TreeViewEventArgs e)
    {
        base.OnAfterSelect(e);
        Invalidate();
        PageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Up and Down skip the headings, which can't be selected.</summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Modifiers == Keys.None && e.KeyCode is Keys.Up or Keys.Down)
        {
            int next = (SelectedNode is null ? -1 : _pageNodes.IndexOf(SelectedNode)) + (e.KeyCode == Keys.Down ? 1 : -1);
            if (next >= 0 && next < _pageNodes.Count) SelectedNode = _pageNodes[next];
            e.Handled = true;
        }
        base.OnKeyDown(e);
    }

    protected override void OnDrawNode(DrawTreeNodeEventArgs e)
    {
        base.OnDrawNode(e);
        if (e.Node is not { } node || e.Bounds.Height <= 0) return;

        var page = node.Tag as NavPage;
        bool current = page is not null && node == SelectedNode;
        var row = new Rectangle(0, e.Bounds.Top, ClientSize.Width, e.Bounds.Height);
        var back = current ? Theme.NavSelection : BackColor;
        using (var brush = new SolidBrush(back)) e.Graphics.FillRectangle(brush, row);

        if (current)
        {
            using var bar = new SolidBrush(Theme.Accent);
            e.Graphics.FillRectangle(bar, 0, row.Top, LogicalToDeviceUnits(4), row.Height);
        }

        if (page?.AdminNote is not null)
        {
            int size = LogicalToDeviceUnits(8);
            var dot = new Rectangle(LogicalToDeviceUnits(10), row.Top + (row.Height - size) / 2, size, size);
            var oldMode = e.Graphics.SmoothingMode;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(Theme.AdminAccent)) e.Graphics.FillEllipse(brush, dot);
            e.Graphics.SmoothingMode = oldMode;
        }

        int left = LogicalToDeviceUnits(page is null ? 8 : 26);
        var font = page is null || current ? _boldFont ??= new Font(Font, FontStyle.Bold) : Font;
        TextRenderer.DrawText(e.Graphics, page?.Title ?? node.Text, font, Rectangle.FromLTRB(left, row.Top, row.Right - 4, row.Bottom),
            page is null ? SystemColors.GrayText : ForeColor, back,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
    }

    /// <summary>The built-in tooltips only work over a node's text; this works over the whole row, including the dot.</summary>
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var node = _pageNodes.Find(n => e.Y >= n.Bounds.Top && e.Y < n.Bounds.Bottom);
        if (node == _hover) return;
        _hover = node;
        if (node?.Tag is NavPage { AdminNote: { } note })
        {
            var text = _elevated ? $"Uses administrator rights for: {note}" : $"Needs \"Restart as administrator\" for: {note}";
            _tip.Show(text, this, LogicalToDeviceUnits(26), node.Bounds.Bottom + 2, 8000);
        }
        else
        {
            _tip.Hide(this);
        }
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        _hover = null;
        _tip.Hide(this);
    }

    protected override void OnFontChanged(EventArgs e)
    {
        _boldFont?.Dispose();
        _boldFont = null;
        base.OnFontChanged(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _boldFont?.Dispose();
            _boldFont = null;
            _tip.Dispose();
        }
        base.Dispose(disposing);
    }
}
