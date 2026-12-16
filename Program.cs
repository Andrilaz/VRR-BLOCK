using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Security;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Mutex instance;
        try { instance = new Mutex(false, @"Global\VRRBlock-{E359E57C-E772-4192-8B14-77C25CCDA38A}"); }
        catch (UnauthorizedAccessException) { return; }
        using (instance)
        {
            try { if (!instance.WaitOne(0)) return; }
            catch (AbandonedMutexException) { }
            try
            {
                CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");
                Thread.CurrentThread.CurrentUICulture = CultureInfo.DefaultThreadCurrentUICulture;
                Win.SetThreadUILanguage(0x0409);
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                using (var window = new MainWindow())
                    Application.Run(window);
            }
            finally { instance.ReleaseMutex(); }
        }
    }
}

internal sealed class MainWindow : Form
{
    private readonly Engine engine = new Engine();
    private readonly List<AppRow> manual = new List<AppRow>();
    private readonly HashSet<string> checkedKeys = new HashSet<string>(AppTarget.Comparer);
    private readonly ImageList icons = new ImageList { ColorDepth = ColorDepth.Depth32Bit };
    private readonly Font uiFont = CreateUiFont();
    private readonly Font heading = new Font("Segoe UI Semibold", 13);
    private readonly Label totals = new Label { AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly Label history = new Label { AutoSize = true, Anchor = AnchorStyles.Right };
    private readonly ImageList spacing = new ImageList { ImageSize = new Size(1, 28) };

    private Control SectionHeader(string title, Label count)
    {
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1 };
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        panel.Controls.Add(new Label { Text = title, Font = heading, AutoSize = true,
            Anchor = AnchorStyles.Left, Margin = new Padding(0, 6, 0, 8) }, 0, 0);
        panel.Controls.Add(count, 1, 0);
        return panel;
    }

    private readonly TextBox search = new TextBox { BorderStyle = BorderStyle.None };
    private readonly SearchPanel searchField = new SearchPanel { Dock = DockStyle.Fill, Height = 30, Margin = new Padding(0, 2, 8, 4) };
    private readonly Label searchLabel = new Label { Text = "Search", AutoSize = true };
    private readonly ActionButton refresh = MakeButton("Refresh");
    private readonly ActionButton add = MakeButton("Add EXE…");
    private readonly ActionButton apply = MakeButton("Disable G-SYNC");
    private readonly ActionButton verify = MakeButton("Verify");
    private readonly ActionButton reapply = MakeButton("Reapply");
    private readonly ActionButton restoreAll = MakeButton("Restore missing");
    private readonly ActionButton rollback = MakeButton("Roll back");
    private readonly ActionButton remove = MakeButton("Remove from log");
    private readonly CheckBox autoRestore = new CheckBox
    {
        Text = "Recreate missing profiles when VRR Block starts", AutoSize = true, Dock = DockStyle.Fill
    };
    private readonly StatusStrip statusBar = new StatusStrip { SizingGrip = false, ShowItemToolTips = true };
    private readonly ToolStripStatusLabel status = new ToolStripStatusLabel
    {
        Spring = true, TextAlign = ContentAlignment.MiddleLeft
    };
    private readonly ProfileList apps = MakeList(true, "Applications", new[] { "Application", "Window title", "PID", "Status" },
        new[] { 182, 280, 65, 185 });
    private readonly ProfileList journal = MakeList(false, "Change log",
        new[] { "Application", "Profile", "Date", "Result" }, new[] { 175, 208, 145, 258 });
    private bool dark, busy, rendering;
    private int themeQueued;
    private Color canvas, line, focus, previousAccent;
    private int themeMode = -1;

    public MainWindow()
    {
        Text = "VRR Block";
        Font = uiFont;
        DoubleBuffered = true;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96, 96);
        ClientSize = new Size(980, 710);
        MinimumSize = new Size(760, 520);
        StartPosition = FormStartPosition.CenterScreen;

        search.AccessibleName = "Search by application name, path, or window title";
        searchField.Controls.Add(search);
        searchField.Controls.Add(searchLabel);
        searchField.Resize += (_, __) => LayoutSearch();
        ResizeEnd += (_, __) => searchField.Invalidate(true);
        searchLabel.SizeChanged += (_, __) => LayoutSearch();
        searchField.Paint += (_, e) =>
        {
            using (var pen = new Pen(search.Focused ? focus : line))
                e.Graphics.DrawRectangle(pen, 0, 0, searchField.Width - 1, searchField.Height - 1);
        };
        searchField.Click += (_, __) => search.Focus();
        searchLabel.Click += (_, __) => search.Focus();
        search.GotFocus += (_, __) => searchField.Invalidate();
        search.LostFocus += (_, __) => searchField.Invalidate();
        search.TextChanged += (_, __) => { if (!busy) { RenderApps(); UpdateActions(); } };
        journal.SmallImageList = spacing;
        apps.SmallImageList = icons;
        icons.Images.Add("generic", SystemIcons.Application);
        apps.ItemChecked += (_, e) =>
        {
            if (rendering || !(e.Item.Tag is AppRow row)) return;
            if (e.Item.Checked) checkedKeys.Add(row.Target.Key);
            else checkedKeys.Remove(row.Target.Key);
            rendering = true;
            try
            {
                foreach (ListViewItem item in apps.Items)
                    if (AppTarget.Comparer.Equals(((AppRow)item.Tag).Target.Key, row.Target.Key))
                        item.Checked = e.Item.Checked;
            }
            finally { rendering = false; }
            UpdateActions();
        };
        journal.SelectedIndexChanged += (_, __) => { if (!rendering) UpdateActions(); };

        var toolbar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4 };
        toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        for (int i = 0; i < 3; i++) toolbar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        toolbar.Controls.Add(searchField, 0, 0);
        toolbar.Controls.Add(refresh, 1, 0);
        toolbar.Controls.Add(add, 2, 0);
        toolbar.Controls.Add(apply, 3, 0);
        apply.Margin = new Padding(0, 2, 0, 4);
        var journalTools = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
        journalTools.Controls.AddRange(new Control[] { verify, reapply, restoreAll, rollback, remove });
        var split = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, Size = new Size(900, 540),
            SplitterDistance = 275, Panel1MinSize = 95, Panel2MinSize = 145, SplitterWidth = 7
        };
        split.Panel1.Controls.Add(apps);
        var journalLayout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        journalLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        journalLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        journalLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        journalLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        journalLayout.Controls.Add(SectionHeader("Profile history", history), 0, 0);
        journalLayout.Controls.Add(journalTools, 0, 1);
        journalLayout.Controls.Add(journal, 0, 2);
        split.Panel2.Controls.Add(journalLayout);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(18, 8, 18, 8)
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(SectionHeader("Applications", totals), 0, 0);
        layout.Controls.Add(toolbar, 0, 1);
        layout.Controls.Add(split, 0, 2);
        layout.Controls.Add(autoRestore, 0, 3);
        autoRestore.Margin = new Padding(0, 6, 0, 2);
        Controls.Add(layout);
        statusBar.Items.Add(status);
        Controls.Add(statusBar);

        Shown += async (_, __) =>
        {
            ActiveControl = apps;
            await Run("Checking profiles…", () => engine.Start(manual.ToArray()));
        };
        refresh.Click += async (_, __) => await Run("Refreshing applications…", () => engine.Refresh(manual.ToArray(), true));
        add.Click += async (_, __) => await AddExecutable();
        apply.Click += async (_, __) => await ApplyChecked();
        verify.Click += async (_, __) => await Run("Verifying profiles…", engine.Verify);
        reapply.Click += async (_, __) =>
        {
            var selected = Selection();
            if (selected != null && (selected.State != LogState.Conflict ||
                MessageBox.Show(this, "Replace the current G-SYNC setting for " + selected.Target.Name + "?",
                    "Review external change", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                    MessageBoxDefaultButton.Button2) == DialogResult.Yes))
                await Run("Updating the profile…", () => engine.ApplyTargets(new[] { selected.Target }));
        };
        restoreAll.Click += async (_, __) => await Run("Restoring reset profiles…", engine.RestoreLost);
        rollback.Click += async (_, __) => await ConfirmSelected(true);
        remove.Click += async (_, __) => await ConfirmSelected(false);
        autoRestore.CheckedChanged += async (_, __) =>
        {
            if (rendering) return;
            bool value = autoRestore.Checked;
            await Run("Saving preference…", () => engine.SetAutoRestore(value));
        };
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        HandleCreated += (_, __) => { themeMode = -1; ApplyTheme(); };
        FormClosing += (_, e) => { if (busy && e.CloseReason == CloseReason.UserClosing) e.Cancel = true; };
        UpdateActions();
    }

    private static Font CreateUiFont()
    {
        var font = new Font("Segoe UI Variable", 9);
        if (font.Name.StartsWith("Segoe UI Variable", StringComparison.OrdinalIgnoreCase)) return font;
        font.Dispose();
        return new Font("Segoe UI", 9);
    }

    private static ActionButton MakeButton(string text) => new ActionButton
    {
        Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlatStyle = FlatStyle.Flat,
        Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 2, 6, 4), MinimumSize = new Size(0, 30)
    };

    private static ProfileList MakeList(bool checkboxes, string name, string[] columns, int[] widths)
    {
        var list = new ProfileList
        {
            Dock = DockStyle.Fill, AccessibleName = name, View = View.Details, CheckBoxes = checkboxes,
            FullRowSelect = true, MultiSelect = false, HideSelection = false, ShowItemToolTips = true,
            BorderStyle = BorderStyle.None, HeaderStyle = ColumnHeaderStyle.Nonclickable
        };
        for (int i = 0; i < columns.Length; i++) list.Columns.Add(columns[i], widths[i]);
        return list;
    }

    private void LayoutSearch()
    {
        searchLabel.Location = new Point(7, (searchField.ClientSize.Height - searchLabel.Height) / 2);
        int left = searchLabel.Right + 6;
        search.SetBounds(left, (searchField.ClientSize.Height - search.PreferredHeight) / 2,
            Math.Max(0, searchField.ClientSize.Width - left - 7), search.PreferredHeight);
    }

    private Task ApplyChecked()
    {
        var targets = engine.Apps.Where(a => checkedKeys.Contains(a.Target.Key))
            .GroupBy(a => a.Target.Key, AppTarget.Comparer).Select(group => group.First().Target).ToArray();
        if (targets.Length == 0) return Task.CompletedTask;
        return Run("Updating profiles…", () => engine.ApplyTargets(targets));
    }

    private LogEntry Selection() => journal.SelectedItems.Count > 0 ? (LogEntry)journal.SelectedItems[0].Tag : null;

    private async Task AddExecutable()
    {
        using (var dialog = new OpenFileDialog
        {
            Title = "Select an executable", Filter = "Executable files (*.exe)|*.exe",
            CheckFileExists = true, RestoreDirectory = true
        })
        {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            var target = Win.TargetFromFile(dialog.FileName);
            if (!manual.Any(a => AppTarget.Comparer.Equals(a.Target.Key, target.Key)))
                manual.Add(new AppRow { Target = target, Title = "Added manually" });
            checkedKeys.Add(target.Key);
            search.Clear();
            await Run("Looking up the profile…", () => engine.Refresh(manual.ToArray(), false));
        }
    }

    private async Task ConfirmSelected(bool undo)
    {
        LogEntry selected = Selection();
        if (selected == null) return;
        string question = undo ? "Restore the original settings for " + selected.Target.Name + "?"
            : "Remove " + selected.Target.Name + " from the log? The driver will keep its current settings.";
        if (MessageBox.Show(this, question, undo ? "Roll back" : "Remove from log",
            MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        if (undo) await Run("Restoring original settings…", () => engine.Rollback(selected));
        else await Run("Removing log entry…", () => engine.Remove(selected));
    }

    private async Task Run(string progress, Func<Report> work)
    {
        if (busy) return;
        busy = true;
        UpdateActions();
        SetStatus(progress);
        try
        {
            Report report = await Task.Run(work);
            if (IsDisposed) return;
            SetStatus(report.Message);
        }
        catch (Exception ex) { SetStatus(Report.Describe(ex)); }
        finally
        {
            busy = false;
            if (!IsDisposed)
            {
                RenderAll();
                UpdateActions();
            }
        }
    }

    private void SetStatus(string message)
    {
        if (IsDisposed) return;
        status.Text = status.ToolTipText = message;
    }

    private void UpdateActions()
    {
        var selected = Selection();
        refresh.Enabled = add.Enabled = verify.Enabled = !busy;
        totals.Text = apps.Items.Count + " shown    /    " + checkedKeys.Count + " selected";
        apply.Enabled = !busy && engine.CanWrite && checkedKeys.Count > 0;
        autoRestore.Enabled = !busy && engine.CanWrite;
        reapply.Enabled = remove.Enabled = !busy && engine.CanWrite && selected != null;
        rollback.Enabled = reapply.Enabled && selected.State != LogState.RolledBack;
        restoreAll.Enabled = !busy && engine.CanWrite && engine.Log.Entries.Any(e => e.CanRestoreAutomatically);
    }

    private void RenderAll()
    {
        var active = new HashSet<string>(engine.Apps.Select(a => a.Target.Path), AppTarget.Comparer);
        foreach (string key in icons.Images.Keys.Cast<string>().Where(k => k != "generic" && !active.Contains(k)).ToArray())
            icons.Images.RemoveByKey(key);
        checkedKeys.IntersectWith(engine.Apps.Select(row => row.Target.Key));
        var entries = engine.Log.Entries.OrderByDescending(e => e.Changed).ToArray();
        int conflicts = entries.Count(e => e.State == LogState.Conflict);
        history.Text = entries.Count(e => e.State == LogState.Applied) + " applied    /    " +
            conflicts + (conflicts == 1 ? " conflict" : " conflicts") + "    /    " + entries.Length + " saved";
        rendering = true;
        try
        {
            autoRestore.Checked = engine.Log.AutoRestore;
            SyncRows(journal, entries, e => e.Target.Key, (row, entry) =>
            {
                SetCells(row, new[]
                {
                    entry.Target.Name, entry.Profile, FormatDate(entry.Changed), ResultText(entry.State)
                });
                row.BackColor = StateColor(entry.State);
                row.ToolTipText = entry.Target.Path +
                    (!entry.CheckedAt.HasValue ? "" : "\nLast checked " + FormatDate(entry.CheckedAt.Value)) +
                    (string.IsNullOrEmpty(entry.Detail) ? "" : "\n" + entry.Detail);
            });
        }
        finally { rendering = false; }
        RenderApps();
    }

    private void RenderApps()
    {
        string filter = search.Text.Trim();
        var visible = engine.Apps.Where(app => Matches(app.Target.Path, filter) ||
            Matches(app.Title, filter) || Matches(app.Target.Package, filter)).ToArray();
        checkedKeys.IntersectWith(visible.Select(app => app.Target.Key));
        rendering = true;
        try
        {
            SyncRows(apps, visible, app => app.Pid + "|" + app.Target.Key, (row, app) =>
            {
                var target = app.Target;
                var image = "generic";
                if (app.Icon != null)
                {
                    image = target.Path;
                    if (!icons.Images.ContainsKey(image)) icons.Images.Add(image, app.Icon);
                }
                SetCells(row, new[]
                {
                    target.Name, app.Title, app.Pid == 0 ? "—" : app.Pid.ToString(), app.State
                });
                if (row.ImageKey != image) row.ImageKey = image;
                bool selected = checkedKeys.Contains(target.Key);
                if (row.Checked != selected) row.Checked = selected;
                row.ToolTipText = target.Path + (target.IsPackaged ? "\n" + target.Package : "") +
                    (string.IsNullOrEmpty(app.Detail) ? "" : "\n" + app.Detail);
            });
        }
        finally { rendering = false; }
    }

    private static void SyncRows<T>(ListView list, T[] data, Func<T, string> key, Action<ListViewItem, T> update)
    {
        var comparer = AppTarget.Comparer;
        bool structureChanged = list.Items.Count != data.Length ||
            data.Where((value, i) => !comparer.Equals(key(value), key((T)list.Items[i].Tag))).Any();
        if (!structureChanged)
        {
            for (int i = 0; i < data.Length; i++)
            {
                list.Items[i].Tag = data[i];
                update(list.Items[i], data[i]);
            }
            return;
        }
        string selected = list.SelectedItems.Count == 0 ? null : key((T)list.SelectedItems[0].Tag);
        string top = list.TopItem == null ? null : key((T)list.TopItem.Tag);
        ListViewItem topRow = null;
        list.BeginUpdate();
        try
        {
            list.Items.Clear();
            foreach (var value in data)
            {
                var row = new ListViewItem { Tag = value };
                update(row, value);
                list.Items.Add(row);
                string id = key(value);
                if (comparer.Equals(id, selected)) row.Selected = row.Focused = true;
                if (comparer.Equals(id, top)) topRow = row;
            }
        }
        finally { list.EndUpdate(); }
        if (topRow != null) list.TopItem = topRow;
    }

    private static void SetCells(ListViewItem row, string[] values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i >= row.SubItems.Count) row.SubItems.Add(values[i]);
            else if (row.SubItems[i].Text != values[i]) row.SubItems[i].Text = values[i];
        }
    }

    private static bool Matches(string text, string filter) =>
        !string.IsNullOrEmpty(text) && text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;

    private static string FormatDate(DateTime utc) =>
        utc.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

    private static string ResultText(LogState state)
    {
        switch (state)
        {
            case LogState.Applied: return "G-SYNC off · Applied";
            case LogState.Lost: return "Profile missing";
            case LogState.Conflict: return "Conflict · Review changes";
            case LogState.Missing: return "Executable not found";
            case LogState.RolledBack: return "Original settings restored";
            case LogState.RollbackPending: return "Rollback not confirmed";
            case LogState.ApplyPending: return "Pending verification";
            case LogState.NeedsApply: return "Ready to disable G-SYNC";
            default: return "Verification failed";
        }
    }

    private Color StateColor(LogState state)
    {
        if (SystemInformation.HighContrast) return SystemColors.Window;
        switch (state)
        {
            case LogState.Applied: return dark ? Color.FromArgb(35, 58, 49) : Color.FromArgb(227, 245, 234);
            case LogState.Conflict:
            case LogState.Lost:
            case LogState.Missing: return dark ? Color.FromArgb(65, 50, 31) : Color.FromArgb(255, 243, 216);
            case LogState.Error:
            case LogState.RollbackPending: return dark ? Color.FromArgb(66, 41, 45) : Color.FromArgb(253, 231, 235);
            default: return journal.BackColor;
        }
    }

    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        QueueTheme();
    }

    private void QueueTheme()
    {
        if (!IsHandleCreated || IsDisposed || Interlocked.Exchange(ref themeQueued, 1) != 0) return;
        try
        {
            BeginInvoke(new Action(() =>
            {
                Interlocked.Exchange(ref themeQueued, 0);
                ApplyTheme();
            }));
        }
        catch (InvalidOperationException) when (IsDisposed || !IsHandleCreated)
        {
            Interlocked.Exchange(ref themeQueued, 0);
        }
    }

    protected override void WndProc(ref Message message)
    {
        base.WndProc(ref message);
        if (message.Msg == 0x031A || message.Msg == 0x0320 ||
            (message.Msg == 0x001A && Marshal.PtrToStringUni(message.LParam) == "ImmersiveColorSet")) QueueTheme();
    }

    private void ApplyTheme()
    {
        if (!IsHandleCreated || IsDisposed) return;
        bool contrast = SystemInformation.HighContrast;
        ApplyPalette(!contrast && Win.IsDarkTheme(), contrast, contrast ? SystemColors.Highlight : Win.Accent());
    }

    private void ApplyPalette(bool darkMode, bool contrast, Color accent)
    {
        dark = darkMode;
        int mode = contrast ? 2 : dark ? 1 : 0;
        if (!contrast && ContrastRatio(accent, dark ? Color.FromArgb(32, 32, 32) : Color.White) < 1.6)
            accent = dark ? Color.FromArgb(113, 175, 250) : Color.FromArgb(43, 92, 175);
        if (!contrast)
            while (ContrastRatio(accent, Color.White) < 4.5)
                accent = Color.FromArgb(accent.R * 9 / 10, accent.G * 9 / 10, accent.B * 9 / 10);
        if (themeMode == mode && previousAccent == accent) return;
        themeMode = mode;
        previousAccent = accent;

        canvas = contrast ? SystemColors.Control : dark ? Color.FromArgb(17, 22, 31) : Color.FromArgb(242, 246, 251);
        var surface = contrast ? SystemColors.Window : dark ? Color.FromArgb(26, 34, 47) : Color.White;
        var header = contrast ? SystemColors.Control : dark ? Color.FromArgb(36, 46, 62) : Color.FromArgb(226, 234, 245);
        var text = contrast ? SystemColors.WindowText : dark ? Color.FromArgb(241, 241, 241) : Color.FromArgb(22, 37, 59);
        var muted = contrast ? SystemColors.GrayText : dark ? Color.FromArgb(167, 167, 167) : Color.FromArgb(98, 98, 98);
        line = contrast ? SystemColors.WindowText : dark ? Color.FromArgb(64, 79, 98) : Color.FromArgb(198, 211, 227);
        focus = contrast ? SystemColors.Highlight : dark ? Color.FromArgb(140, 191, 251) : Color.FromArgb(41, 88, 159);
        BackColor = statusBar.BackColor = canvas;
        ForeColor = statusBar.ForeColor = status.ForeColor = search.ForeColor = text;
        search.BackColor = searchField.BackColor = searchLabel.BackColor = surface;
        totals.ForeColor = history.ForeColor = searchLabel.ForeColor = muted;
        searchField.Invalidate();
        foreach (var button in new[] { refresh, add, apply, verify, reapply, restoreAll, rollback, remove })
        {
            bool primary = button == apply;
            Color face = primary ? accent : surface;
            Color ink = primary ? (contrast ? SystemColors.HighlightText : Color.White) : text;
            button.SetColors(face, ink, primary ? accent : line, header, muted);
        }
        foreach (var list in new[] { apps, journal })
            list.SetColors(surface, text, header, line, dark, contrast);
        Win.StyleWindow(Handle, dark, contrast);
        foreach (ListViewItem item in journal.Items) item.BackColor = StateColor(((LogEntry)item.Tag).State);
    }

    private static double ContrastRatio(Color first, Color second)
    {
        double a = Luminance(first), b = Luminance(second);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance(Color color) =>
        0.2126 * Linear(color.R) + 0.7152 * Linear(color.G) + 0.0722 * Linear(color.B);

    private static double Linear(byte component)
    {
        double channel = component / 255.0;
        return channel <= 0.04045 ? channel / 12.92 : Math.Pow((channel + 0.055) / 1.055, 2.4);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged;
            spacing.Dispose();
            heading.Dispose();
            icons.Dispose();
            if (!busy) engine.Dispose();
            uiFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class SearchPanel : Panel
{
    internal SearchPanel()
    {
        // Repaint the old right border above and below the native edit control as the field grows.
        SetStyle(ControlStyles.UserPaint | ControlStyles.ResizeRedraw |
            ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }
}

internal sealed class ActionButton : Button
{
    private Color face = SystemColors.Control, ink = SystemColors.ControlText, border = SystemColors.ControlDark;
    private Color disabledFace = SystemColors.Control, disabledInk = SystemColors.GrayText;
    private bool hover, pressed;

    internal ActionButton()
    {
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        UseVisualStyleBackColor = false;
    }

    internal void SetColors(Color background, Color foreground, Color outline, Color inactive, Color muted)
    {
        face = background; ink = foreground; border = outline;
        disabledFace = inactive; disabledInk = muted;
        BackColor = background;
        ForeColor = foreground;
        Invalidate();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Color fill = !Enabled ? disabledFace : pressed || hover ? Shade(pressed) : face;
        Color text = Enabled ? ink : disabledInk;
        e.Graphics.Clear(Parent?.BackColor ?? SystemColors.Control);
        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        int d = Math.Min(Math.Min(Width, Height) - 1, Math.Max(4, Height / 3));
        if (d <= 0) return;
        using (var path = new System.Drawing.Drawing2D.GraphicsPath())
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(Enabled ? border : disabledInk))
        {
            path.AddArc(0, 0, d, d, 180, 90);
            path.AddArc(Width - d - 1, 0, d, d, 270, 90);
            path.AddArc(Width - d - 1, Height - d - 1, d, d, 0, 90);
            path.AddArc(0, Height - d - 1, d, d, 90, 90);
            path.CloseFigure();
            e.Graphics.FillPath(brush, path);
            if (Enabled || SystemInformation.HighContrast) e.Graphics.DrawPath(pen, path);
        }
        TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, text,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        if (Enabled && Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), text, fill);
    }

    private Color Shade(bool down)
    {
        int target = ink.GetBrightness() > 0.5f ? 0 : 255;
        int amount = down ? 23 : 13;
        return Color.FromArgb((face.R * (255 - amount) + target * amount) / 255,
            (face.G * (255 - amount) + target * amount) / 255, (face.B * (255 - amount) + target * amount) / 255);
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = pressed = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
}

internal sealed class ProfileList : ListView
{
    private readonly ListHeader header;
    private bool dark, contrast;

    internal ProfileList()
    {
        DoubleBuffered = true;
        header = new ListHeader(this);
    }

    protected override void OnSizeChanged(EventArgs e)
    {
        base.OnSizeChanged(e);
        FitColumns();
    }

    private void FitColumns()
    {
        if (!IsHandleCreated || Columns.Count != 4) return;
        int available = ClientSize.Width - Columns[0].Width - Columns[2].Width - Columns[3].Width;
        Columns[1].Width = Math.Max(Font.Height * 9, available - SystemInformation.VerticalScrollBarWidth);
    }

    internal void SetColors(Color surface, Color text, Color headerColor, Color border, bool darkMode, bool highContrast)
    {
        BackColor = surface;
        ForeColor = text;
        header.Background = headerColor;
        header.Border = border;
        dark = darkMode;
        contrast = highContrast;
        if (IsHandleCreated) ApplyStyle();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        ApplyStyle();
        FitColumns();
    }

    protected override void OnHandleDestroyed(EventArgs e)
    {
        header.ReleaseHandle();
        base.OnHandleDestroyed(e);
    }

    private void ApplyStyle()
    {
        Win.StyleList(Handle, dark, contrast);
        header.Attach(Win.ListHeaderHandle(Handle));
        Invalidate(true);
    }

    private sealed class ListHeader : NativeWindow
    {
        private readonly ProfileList list;
        internal Color Background = SystemColors.Control, Border = SystemColors.ControlDark;

        internal ListHeader(ProfileList list) { this.list = list; }

        internal void Attach(IntPtr handle)
        {
            if (Handle == handle) return;
            if (Handle != IntPtr.Zero) ReleaseHandle();
            if (handle != IntPtr.Zero) AssignHandle(handle);
        }

        protected override void WndProc(ref Message message)
        {
            switch (message.Msg)
            {
                case 0x000F: // WM_PAINT
                    Win.PaintHeaderWindow(Handle, list, Background, Border);
                    return;
                case 0x0318: // WM_PRINTCLIENT
                    Win.DrawHeader(Handle, message.WParam, list, Background, Border);
                    return;
                case 0x0014: // WM_ERASEBKGND
                    message.Result = new IntPtr(1);
                    return;
                default:
                    base.WndProc(ref message);
                    break;
            }
        }
    }
}

[DataContract]
internal sealed class AppTarget
{
    internal static readonly StringComparer Comparer = StringComparer.OrdinalIgnoreCase;

    [DataMember(Name = "exe")] public string Name;
    [DataMember(Name = "path")] public string Path;
    [DataMember(Name = "package", EmitDefaultValue = false)] public string Package;

    internal string Key => IsPackaged ? Package : Path;
    internal bool IsPackaged => !string.IsNullOrEmpty(Package);
}

internal sealed class AppRow
{
    internal AppTarget Target;
    internal string Title, State = "Not checked";
    internal string Detail;
    internal int Pid;
    internal Icon Icon;
}

internal enum LogState { ApplyPending, Applied, Lost, Missing, Error, RollbackPending, RolledBack, NeedsApply, Conflict }
internal enum ApplyMode { None, LegacyHalfVsync, DisableGsync }

[DataContract]
internal sealed class SettingChange
{
    [DataMember(Name = "id")] public uint Id;
    [DataMember(Name = "original")] public uint? Original;
    [DataMember(Name = "value", EmitDefaultValue = false)] public uint? Value;

    internal uint Applied => Value ?? NvApi.FormerValue(Id);
}

[DataContract]
internal sealed class LogEntry
{
    [DataMember(Name = "app")] public AppTarget Target;
    [DataMember(Name = "profile")] public string Profile;
    [DataMember(Name = "createdProfile")] public bool Created;
    [DataMember(Name = "original", EmitDefaultValue = false)] public uint? LegacyOriginal;
    [DataMember(Name = "applied", EmitDefaultValue = false)] public uint LegacyApplied;
    [DataMember(Name = "settings", EmitDefaultValue = false)] public List<SettingChange> Settings;
    [DataMember(Name = "changed")] public DateTime Changed;
    [DataMember(Name = "checked", EmitDefaultValue = false)] public DateTime? CheckedAt;
    [DataMember(Name = "state")] public LogState State;
    [DataMember(Name = "detail", EmitDefaultValue = false)] public string Detail;
    [DataMember(Name = "switchToVsync", EmitDefaultValue = false)] public bool SwitchToVsync;
    [DataMember(Name = "pendingMode", EmitDefaultValue = false)] public ApplyMode PendingMode;

    internal bool HasFixedSettings => Settings.Any(s => s.Id != NvApi.VsyncMode && s.Applied == NvApi.FixedRefresh);
    internal bool IsGsyncOff => Settings.Count == 1 && Settings[0].Id == NvApi.VrrOverride && Settings[0].Applied == NvApi.ForceOff;
    internal bool CanRestoreAutomatically => Created && State == LogState.Lost && IsGsyncOff && PendingMode == ApplyMode.None;

    internal uint? Expected(SettingChange setting)
    {
        if (PendingMode == ApplyMode.None) return setting.Applied;
        return setting.Id == NvApi.ModeSetting(PendingMode) ? NvApi.ModeValue(PendingMode) : setting.Original;
    }
}

[DataContract]
internal sealed class LogData
{
    [DataMember(Name = "autoRestore")] public bool AutoRestore;
    [DataMember(Name = "entries", IsRequired = true)] public List<LogEntry> Entries = new List<LogEntry>();
}

internal sealed class LogFile
{
    private readonly string path, testPath, releasePath;
    private readonly DataContractJsonSerializer serializer = new DataContractJsonSerializer(typeof(LogData));

    internal LogFile(string directory = null)
    {
        directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "VRRBlock");
        path = Path.Combine(directory, "log-v2.json");
        testPath = Path.Combine(directory, "log-gsync-test.json");
        releasePath = Path.Combine(directory, "log.json");
    }

    internal LogData Load()
    {
        try
        {
            var current = ReadIfPresent(path);
            if (current != null) return current;
            if (!File.Exists(path + ".bak"))
                return ReadIfPresent(testPath) ?? ReadIfPresent(releasePath) ?? new LogData();
        }
        catch (Exception ex) when (ex is SerializationException || ex is System.Xml.XmlException || ex is FormatException)
        {
            if (!File.Exists(path + ".bak")) throw;
        }
        throw new InvalidDataException("Check the backup before restoring it: " + path + ".bak");
    }

    private LogData ReadIfPresent(string filename)
    {
        try
        {
            using (var file = File.OpenRead(filename))
            {
                var data = (LogData)serializer.ReadObject(file);
                if (data?.Entries == null || data.Entries.Any(e => e?.Target == null ||
                    string.IsNullOrWhiteSpace(e.Target.Name) || string.IsNullOrWhiteSpace(e.Target.Path) ||
                    string.IsNullOrWhiteSpace(e.Profile) ||
                    !Enum.IsDefined(typeof(LogState), e.State)) ||
                    data.Entries.Select(e => e.Target.Key).Distinct(AppTarget.Comparer).Count() != data.Entries.Count)
                    throw new SerializationException("Invalid change log format.");
                foreach (var entry in data.Entries)
                {
                    if (entry.Settings == null && entry.LegacyApplied == NvApi.HalfRefresh)
                    {
                        entry.Settings = new List<SettingChange>
                        {
                            new SettingChange { Id = NvApi.VsyncMode, Original = entry.LegacyOriginal }
                        };
                        entry.LegacyApplied = 0;
                        entry.LegacyOriginal = null;
                    }
                    if (entry.Settings == null || entry.Settings.Count == 0 ||
                        entry.Settings.Any(s => s == null || !NvApi.SupportedSettings.Contains(s.Id) ||
                            (s.Applied != NvApi.FormerValue(s.Id) && (s.Id != NvApi.VrrOverride || s.Applied != NvApi.ForceOff))) ||
                        entry.Settings.Select(s => s.Id).Distinct().Count() != entry.Settings.Count ||
                        entry.Settings.Count(s => s.Id != NvApi.VsyncMode && s.Applied == NvApi.FixedRefresh) == 1 ||
                        !Enum.IsDefined(typeof(ApplyMode), entry.PendingMode) ||
                        (entry.PendingMode != ApplyMode.None && !entry.Settings.Any(s => s.Id == NvApi.ModeSetting(entry.PendingMode))) ||
                        (entry.SwitchToVsync && (!entry.HasFixedSettings ||
                            !entry.Settings.Any(s => s.Id == NvApi.VsyncMode))))
                        throw new SerializationException("Invalid settings in the change log.");
                    if (entry.SwitchToVsync)
                    {
                        entry.PendingMode = ApplyMode.LegacyHalfVsync;
                        entry.SwitchToVsync = false;
                    }
                }
                return data;
            }
        }
        catch (FileNotFoundException) { return null; }
        catch (DirectoryNotFoundException) { return null; }
    }

    internal void Save(LogData data)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        string temporary = path + ".tmp";
        try
        {
            using (var file = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                serializer.WriteObject(file, data);
                file.Flush(true);
            }
            if (File.Exists(path)) File.Replace(temporary, path, path + ".bak");
            else
            {
                File.Copy(temporary, path + ".bak", false);
                File.Move(temporary, path);
            }
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}

internal sealed class Report
{
    private string firstError, nvapiError;
    private int errors;
    internal string Summary;
    internal string Message => errors == 0 ? Summary : Summary + " Errors: " + errors + ". " + firstError +
        (nvapiError == null ? "" : " " + nvapiError);

    internal void Fail(Exception ex, string app = null)
    {
        string detail = Describe(ex);
        if (errors++ == 0) firstError = string.IsNullOrEmpty(app) ? detail : app + " — " + detail;
        else if (nvapiError == null && ex is NvApiException && !firstError.Contains(detail)) nvapiError = detail;
    }

    internal static string Describe(Exception ex)
    {
        if (ex is DllNotFoundException) return "NVIDIA driver not found (nvapi64.dll).";
        if (ex is EntryPointNotFoundException) return "The NVIDIA driver does not support nvapi_QueryInterface.";
        if (ex is BadImageFormatException) return "Could not load 64-bit NVAPI.";
        if (ex is UnauthorizedAccessException || ex is SecurityException) return "Access denied. Check administrator permissions.";
        return ex.Message;
    }
}

internal sealed class Engine : IDisposable
{
    private readonly LogFile logFile;

    internal Engine(LogFile file = null, IDriver driver = null)
    {
        logFile = file ?? new LogFile();
        api = driver;
    }
    private readonly Dictionary<string, Icon> iconCache = new Dictionary<string, Icon>(AppTarget.Comparer);
    private AppRow[] running = Array.Empty<AppRow>();
    private IDriver api;

    internal AppRow[] Apps { get; private set; } = Array.Empty<AppRow>();
    internal LogData Log { get; private set; } = new LogData();
    internal bool CanWrite { get; private set; }
    private IDriver Api => api ?? (api = new NvApi());

    internal Report Start(AppRow[] manual)
    {
        var report = new Report();
        try
        {
            Log = logFile.Load();
            CanWrite = true;
        }
        catch (Exception ex)
        {
            report.Fail(new InvalidOperationException("Could not read the change log. Changes are disabled. " + Report.Describe(ex)));
        }
        Scan(manual, true, report);
        ReadProfiles(report, true);
        int restored = Log.AutoRestore && CanWrite ? RestoreVerified(report) : 0;
        report.Summary = ScanSummary() + " " + JournalSummary() +
            (Log.AutoRestore ? " Restored: " + restored + "." : "");
        return report;
    }

    internal Report Refresh(AppRow[] manual, bool rescan)
    {
        var report = new Report();
        Scan(manual, rescan, report);
        ReadProfiles(report, false);
        report.Summary = ScanSummary();
        return report;
    }

    private void Scan(AppRow[] manual, bool rescan, Report report)
    {
        if (rescan)
        {
            try { running = Win.ScanApps().ToArray(); }
            catch (Exception ex) { report.Fail(ex); }
        }
        var runningKeys = new HashSet<string>(running.Select(row => row.Target.Key), AppTarget.Comparer);
        Apps = running.Concat(manual.Where(row => !runningKeys.Contains(row.Target.Key)))
            .OrderBy(row => row.Target.Name, AppTarget.Comparer).ThenBy(row => row.Target.Path, AppTarget.Comparer).ToArray();
        var active = new HashSet<string>(Apps.Select(a => a.Target.Path), AppTarget.Comparer);
        foreach (string stale in iconCache.Keys.Where(k => !active.Contains(k)).ToArray())
        {
            iconCache[stale]?.Dispose();
            iconCache.Remove(stale);
        }
        foreach (var row in Apps)
        {
            if (!iconCache.TryGetValue(row.Target.Path, out var icon))
            {
                try { icon = Icon.ExtractAssociatedIcon(row.Target.Path); }
                catch (ArgumentException) { }
                catch (IOException) { }
                catch (System.ComponentModel.Win32Exception) { }
                catch (UnauthorizedAccessException) { }
                iconCache.Add(row.Target.Path, icon);
            }
            row.Icon = icon;
        }
    }

    private string ScanSummary() => "Applications: " + Apps.Length + ".";

    private string JournalSummary() =>
        "Log entries: " + Log.Entries.Count + ". Missing VRR Block profiles: " + Log.Entries.Count(e => e.CanRestoreAutomatically) + ".";

    internal Report Verify()
    {
        var report = new Report();
        ReadProfiles(report, true);
        report.Summary = "Verification complete. " + JournalSummary();
        return report;
    }

    private void ReadProfiles(Report report, bool verifyLog)
    {
        foreach (var row in Apps) row.State = "Not checked";
        try
        {
            Api.InSession(drs =>
            {
                if (verifyLog)
                    foreach (var entry in Log.Entries) VerifyEntry(drs, entry, report);
                foreach (var row in Apps)
                {
                    row.Detail = null;
                    try
                    {
                        var profile = drs.Find(row.Target, out _);
                        if (profile == IntPtr.Zero) { row.State = "No profile"; continue; }
                        var info = drs.Info(profile);
                        bool gsyncOff = drs.ReadLocal(profile, NvApi.VrrOverride) == NvApi.ForceOff;
                        if (drs.IsProtected(profile, info))
                            row.Detail = "Profile '" + info.Name + "' is shared or predefined.";
                        row.State = gsyncOff ? "G-SYNC off" : row.Detail == null ? "Profile found" : "Protected profile";
                    }
                    catch (Exception ex)
                    {
                        row.Detail = Report.Describe(ex);
                        report.Fail(ex, row.Target.Name);
                    }
                }
            });
        }
        catch (Exception ex)
        {
            report.Fail(ex);
            if (verifyLog)
                foreach (var entry in Log.Entries)
                    SetCheckError(entry, ex);
        }
        if (verifyLog && CanWrite && Log.Entries.Count > 0)
        {
            try { logFile.Save(Log); }
            catch (Exception ex) { report.Fail(ex); }
        }
    }

    private void VerifyEntry(IProfileSession drs, LogEntry entry, Report report)
    {
        try
        {
            entry.CheckedAt = DateTime.UtcNow;
            entry.Detail = null;
            if (entry.State == LogState.RolledBack) return;
            if (!entry.IsGsyncOff && entry.PendingMode == ApplyMode.None && entry.State != LogState.RollbackPending)
            {
                entry.State = Win.TargetExists(entry.Target) ? LogState.NeedsApply : LogState.Missing;
                return;
            }
            var profile = drs.Find(entry.Target, out string binding);
            bool exists = profile != IntPtr.Zero;
            bool sameProfile = exists && AppTarget.Comparer.Equals(drs.Info(profile).Name, entry.Profile);
            if (exists && !sameProfile)
            {
                if (entry.State != LogState.RollbackPending) entry.State = LogState.Conflict;
                entry.Detail = "The application is linked to another profile. Review it before reapplying.";
                return;
            }
            if (exists) CheckBinding(entry.Target, binding);
            bool missing = !exists && !drs.HasProfile(entry.Profile);
            if (entry.State == LogState.RollbackPending)
            {
                bool restored = sameProfile ? entry.Settings.All(s => drs.ReadLocal(profile, s.Id) == s.Original)
                    : missing && (entry.Created || entry.Settings.All(s => !s.Original.HasValue));
                if (restored)
                    entry.State = LogState.RolledBack;
                else entry.Detail = "You can retry the rollback.";
                return;
            }
            bool confirmed = sameProfile &&
                entry.Settings.All(s => drs.ReadLocal(profile, s.Id) == entry.Expected(s));
            entry.State = !Win.TargetExists(entry.Target) ? LogState.Missing
                : entry.PendingMode == ApplyMode.LegacyHalfVsync ? LogState.NeedsApply
                : confirmed ? LogState.Applied
                : missing && entry.Created && entry.PendingMode == ApplyMode.None ? LogState.Lost : LogState.Conflict;
            if (confirmed && entry.PendingMode != ApplyMode.None)
            {
                uint activeId = NvApi.ModeSetting(entry.PendingMode);
                uint activeValue = NvApi.ModeValue(entry.PendingMode);
                entry.Settings.RemoveAll(s => s.Id != activeId);
                entry.Settings[0].Value = activeValue;
                entry.PendingMode = ApplyMode.None;
            }
            if (entry.State == LogState.Conflict)
                entry.Detail = "Profile or setting changed outside VRR Block. Review before reapplying.";
        }
        catch (Exception ex)
        {
            SetCheckError(entry, ex);
            report.Fail(ex, entry.Target.Name);
        }
    }

    private static void SetCheckError(LogEntry entry, Exception ex)
    {
        entry.CheckedAt = DateTime.UtcNow;
        entry.Detail = Report.Describe(ex);
        if (entry.State != LogState.RollbackPending && entry.State != LogState.RolledBack)
            entry.State = LogState.Error;
    }

    internal Report ApplyTargets(AppTarget[] targets)
    {
        var report = new Report();
        int confirmed = ApplyMany(targets, report);
        report.Summary = "G-SYNC off confirmed for " + confirmed + " of " + targets.Length + "." +
            (confirmed == 0 ? "" : " Restart the selected applications.");
        return report;
    }

    internal Report RestoreLost()
    {
        var report = new Report();
        ReadProfiles(report, true);
        int restored = RestoreVerified(report);
        report.Summary = "Restored: " + restored + ". " + JournalSummary();
        return report;
    }

    private int RestoreVerified(Report report)
    {
        var targets = Log.Entries.Where(e => e.CanRestoreAutomatically).Select(e => e.Target).ToArray();
        if (targets.Length == 0) return 0;
        return ApplyMany(targets, report, true);
    }

    private int ApplyMany(AppTarget[] targets, Report report, bool automatic = false)
    {
        var saved = new List<LogEntry>();
        foreach (var target in targets)
        {
            try
            {
                saved.Add(ApplyOne(target, automatic));
            }
            catch (Exception ex) { report.Fail(ex, target.Name); }
        }
        ReadProfiles(report, true);
        var unconfirmed = saved.Where(e => e.State != LogState.Applied).ToArray();
        foreach (var entry in unconfirmed)
            report.Fail(new InvalidOperationException(entry.Detail ??
                "The driver returned different values after saving. Select Verify to check again."), entry.Target.Name);
        return saved.Count - unconfirmed.Length;
    }

    private LogEntry ApplyOne(AppTarget target, bool automatic)
    {
        if (!Win.TargetExists(target)) throw new InvalidOperationException("Executable not found.");
        var previous = Log.Entries.Find(e => AppTarget.Comparer.Equals(e.Target.Key, target.Key));
        LogEntry entry = null;
        Api.InSession(drs =>
        {
            var profile = drs.Find(target, out string binding);
            bool created = profile == IntPtr.Zero;
            // A profile can change between verification and this new session.
            if (automatic && (!created || previous?.CanRestoreAutomatically != true || drs.HasProfile(previous.Profile)))
                throw new InvalidOperationException("Profile changed during restore. Verify again.");
            bool tracked = previous != null && previous.State != LogState.RolledBack;
            if (created && tracked && drs.HasProfile(previous.Profile))
                throw new InvalidOperationException("The previous profile exists but is no longer linked.");
            if (created) profile = drs.CreateFor(target, out binding);
            var info = drs.RequirePrivate(profile);
            CheckBinding(target, binding);
            bool sameProfile = !created && tracked &&
                AppTarget.Comparer.Equals(previous.Profile, info.Name);
            if (!created && tracked && !sameProfile && drs.HasProfile(previous.Profile))
                throw new InvalidOperationException("The previous profile still exists, but the application is now linked to a different profile.");
            var snapshots = sameProfile ? previous.Settings.Select(s =>
                new SettingChange { Id = s.Id, Original = s.Original, Value = s.Value }).ToList() : new List<SettingChange>();
            const uint id = NvApi.VrrOverride;
            const uint value = NvApi.ForceOff;
            uint? currentModeValue = drs.ReadLocal(profile, id);
            var selected = snapshots.Find(s => s.Id == id);
            if (selected == null)
                snapshots.Add(new SettingChange { Id = id, Original = currentModeValue, Value = value });
            bool changed = currentModeValue != value;
            if (changed) drs.Write(profile, id, value);

            // Restore overrides managed by earlier versions of VRR Block.
            foreach (var setting in snapshots)
            {
                if (setting.Id == id) continue;
                uint? current = drs.ReadLocal(profile, setting.Id);
                if (current == setting.Original) continue;
                if (!current.HasValue)
                {
                    setting.Original = null;
                    continue;
                }
                if (current != setting.Applied && current != previous.Expected(setting))
                    throw new InvalidOperationException("A setting was changed outside VRR Block. The original values are still in the log.");
                drs.Write(profile, setting.Id, setting.Original);
                changed = true;
            }
            // Retain both modes' snapshots until a fresh session confirms the switch.
            var pending = snapshots.Count > 1 ? ApplyMode.DisableGsync : ApplyMode.None;
            if (pending == ApplyMode.None) snapshots[0].Value = value;
            entry = new LogEntry
            {
                Target = target, Profile = info.Name, Created = created || (sameProfile && previous.Created),
                Settings = snapshots, PendingMode = pending,
                Changed = DateTime.UtcNow, State = LogState.ApplyPending
            };
            SaveEntry(previous, entry);
            if (created || changed) drs.Commit();
        });
        return entry;
    }

    private void CheckBinding(AppTarget target, string binding)
    {
        string normalized = binding.Replace('/', '\\');
        if (AppTarget.Comparer.Equals(normalized, target.Key)) return;
        if (target.IsPackaged || !AppTarget.Comparer.Equals(normalized, target.Name))
            throw new InvalidOperationException("The driver matched the application to a different entry: " + binding + ".");
        bool duplicate = Apps.Select(a => a.Target).Concat(Log.Entries.Select(e => e.Target)).Any(other =>
            !other.IsPackaged && AppTarget.Comparer.Equals(other.Name, target.Name) &&
            !AppTarget.Comparer.Equals(other.Path, target.Path));
        if (duplicate) throw new InvalidOperationException("The driver matched by filename, and executables with that name exist in different folders.");
    }

    internal Report Rollback(LogEntry entry)
    {
        var report = new Report { Summary = "Rollback incomplete." };
        try
        {
            Api.InSession(drs =>
            {
                var profile = drs.Find(entry.Target, out string binding);
                bool changed = false;
                if (profile == IntPtr.Zero)
                {
                    if (entry.Created && drs.HasProfile(entry.Profile))
                        throw new InvalidOperationException("The profile created by VRR Block is no longer linked to the application.");
                    if (!entry.Created && entry.Settings.Any(s => s.Original.HasValue))
                        throw new InvalidOperationException("The original driver profile is missing.");
                }
                else
                {
                    var info = drs.RequirePrivate(profile);
                    if (!AppTarget.Comparer.Equals(info.Name, entry.Profile))
                        throw new InvalidOperationException("The application is now linked to a different profile.");
                    CheckBinding(entry.Target, binding);
                    var current = entry.Settings.ToDictionary(s => s.Id, s => drs.ReadLocal(profile, s.Id));
                    if (entry.Settings.Any(s => current[s.Id].HasValue && current[s.Id] != s.Applied &&
                        current[s.Id] != s.Original && current[s.Id] != entry.Expected(s)))
                        throw new InvalidOperationException("A profile setting was changed outside VRR Block.");
                    foreach (var setting in entry.Settings.Where(s => current[s.Id] != s.Original))
                    {
                        drs.Write(profile, setting.Id, setting.Original);
                        changed = true;
                    }
                    if (entry.Created && drs.Info(profile).NumSettings == 0)
                    {
                        drs.Delete(profile);
                        changed = true;
                    }
                }
                SaveState(entry, LogState.RollbackPending);
                if (changed) drs.Commit();
                entry.Changed = DateTime.UtcNow;
                entry.CheckedAt = null;
                entry.Detail = null;
            });
            // Only a new DRS session can confirm the persisted values.
        }
        catch (Exception ex) { report.Fail(ex, entry.Target.Name); }
        ReadProfiles(report, true);
        if (entry.State == LogState.RolledBack)
            report.Summary = "Original settings restored. Restart the application.";
        return report;
    }

    private void SaveState(LogEntry entry, LogState state)
    {
        LogState old = entry.State;
        entry.State = state;
        try { logFile.Save(Log); }
        catch { entry.State = old; throw; }
    }

    private void SaveEntry(LogEntry previous, LogEntry replacement)
    {
        int index = previous == null ? Log.Entries.Count : Log.Entries.IndexOf(previous);
        if (previous == null) Log.Entries.Add(replacement);
        else Log.Entries[index] = replacement;
        try { logFile.Save(Log); }
        catch
        {
            if (previous == null) Log.Entries.RemoveAt(index);
            else Log.Entries[index] = previous;
            throw;
        }
    }

    internal Report Remove(LogEntry entry)
    {
        int index = Log.Entries.IndexOf(entry);
        Log.Entries.RemoveAt(index);
        try { logFile.Save(Log); }
        catch { Log.Entries.Insert(index, entry); throw; }
        return new Report { Summary = "Log entry removed." };
    }

    internal Report SetAutoRestore(bool enabled)
    {
        bool old = Log.AutoRestore;
        Log.AutoRestore = enabled;
        try { logFile.Save(Log); }
        catch { Log.AutoRestore = old; throw; }
        return new Report { Summary = enabled ? "Automatic restore enabled." : "Automatic restore disabled." };
    }

    public void Dispose()
    {
        api?.Dispose();
        foreach (var icon in iconCache.Values) icon?.Dispose();
    }
}

internal sealed class NvApiException : Exception
{
    internal NvApiException(string message) : base(message) { }
}

internal interface IDriver : IDisposable
{
    void InSession(Action<IProfileSession> work);
}

internal interface IProfileSession
{
    IntPtr Find(AppTarget target, out string binding);
    NvApi.Profile Info(IntPtr profile);
    bool HasProfile(string name);
    NvApi.Profile RequirePrivate(IntPtr profile);
    bool IsProtected(IntPtr profile, NvApi.Profile info);
    IntPtr CreateFor(AppTarget target, out string binding);
    uint? ReadLocal(IntPtr profile, uint id);
    void Write(IntPtr profile, uint id, uint? value);
    void Delete(IntPtr profile);
    void Commit();
}

internal sealed unsafe class NvApi : IDriver
{
    internal const uint HalfRefresh = 0x32610244;
    internal const uint VsyncMode = 0x00A879CF, FixedRefresh = 4, ForceOff = 1;
    internal const uint VrrOverride = 0x10A879CF, VrrRequest = 0x10A879AC;
    internal static readonly uint[] SupportedSettings = { VrrOverride, VrrRequest, VsyncMode };
    internal static uint FormerValue(uint id) => id == VsyncMode ? HalfRefresh : FixedRefresh;
    internal static uint ModeSetting(ApplyMode mode) => mode == ApplyMode.DisableGsync ? VrrOverride : VsyncMode;
    internal static uint ModeValue(ApplyMode mode) => mode == ApplyMode.DisableGsync ? ForceOff : HalfRefresh;
    private const int SettingNotFound = -160, ExecutableNotFound = -166, ProfileNotFound = -163, ProfileNameInUse = -164;
    private const int UnicodeLength = 2048;

    // nvapi.h: profile v1, application v4 and setting v1.
    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    internal struct Profile
    {
        internal uint Version;
        internal fixed char ProfileName[UnicodeLength];
        internal uint GpuSupport, IsPredefined, NumApps, NumSettings;
        internal string Name { get { fixed (char* name = ProfileName) return StringFrom(name); } }
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    internal struct ApplicationV4
    {
        internal uint Version, IsPredefined;
        internal fixed char AppName[UnicodeLength];
        internal fixed char FriendlyName[UnicodeLength];
        internal fixed char Launcher[UnicodeLength];
        internal fixed char FileInFolder[UnicodeLength];
        internal uint Flags;
        internal fixed char CommandLine[UnicodeLength];
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, Size = 4100, CharSet = CharSet.Unicode)]
    internal struct SettingValue
    {
        internal uint Dword;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4, CharSet = CharSet.Unicode)]
    internal struct Setting
    {
        internal uint Version;
        internal fixed char Name[UnicodeLength];
        internal uint Id, Type, Location, IsCurrentPredefined, IsPredefinedValid;
        internal SettingValue Predefined, Current;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int LibraryAction();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ErrorMessage(int code, [Out, MarshalAs(UnmanagedType.LPStr)] StringBuilder message);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int EnumGpus([Out, MarshalAs(UnmanagedType.LPArray, SizeConst = 64)] IntPtr[] handles, out uint count);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionCreate(out IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SessionAction(IntPtr session);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProfileHandle(IntPtr session, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProfileAction(IntPtr session, IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProfileInfo(IntPtr session, IntPtr profile, ref Profile info);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int ProfileCreate(IntPtr session, ref Profile info, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FindApp(IntPtr session, [In, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name,
        out IntPtr profile, ref ApplicationV4 app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int FindProfile(IntPtr session, [In, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, out IntPtr profile);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int CreateApp(IntPtr session, IntPtr profile, ref ApplicationV4 app);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int GetSetting(IntPtr session, IntPtr profile, uint id, ref Setting setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int SetSetting(IntPtr session, IntPtr profile, ref Setting setting);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    private delegate int DeleteSetting(IntPtr session, IntPtr profile, uint id);

    [DllImport("nvapi64.dll", EntryPoint = "nvapi_QueryInterface", CallingConvention = CallingConvention.Cdecl, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr QueryInterface(uint id);

    private LibraryAction unload;
    private readonly ErrorMessage errorMessage;
    private readonly SessionCreate create;
    private readonly SessionAction destroy, load, save;
    private readonly ProfileHandle getBase, getGlobal;
    private readonly ProfileInfo getInfo;
    private readonly ProfileCreate createProfile;
    private readonly ProfileAction deleteProfile;
    private readonly FindApp findApp;
    private readonly FindProfile findProfile;
    private readonly CreateApp createApp;
    private readonly GetSetting getSetting;
    private readonly SetSetting setSetting;
    private readonly DeleteSetting deleteSetting;

    internal NvApi()
    {
        if (Marshal.SizeOf<Profile>() != 4116 || Marshal.SizeOf<ApplicationV4>() != 20492 ||
            Marshal.SizeOf<Setting>() != 12320 || Marshal.OffsetOf<Setting>(nameof(Setting.Current)).ToInt32() != 8220)
            throw new InvalidOperationException("Incompatible NVAPI structure layout.");

        errorMessage = Bind<ErrorMessage>(0x6C2D048C, "GetErrorMessage");
        var initialize = Bind<LibraryAction>(0x0150E828, "Initialize");
        create = Bind<SessionCreate>(0x0694D52E, "DRS_CreateSession");
        destroy = Bind<SessionAction>(0xDAD9CFF8, "DRS_DestroySession");
        load = Bind<SessionAction>(0x375DBD6B, "DRS_LoadSettings");
        save = Bind<SessionAction>(0xFCBC7E14, "DRS_SaveSettings");
        getBase = Bind<ProfileHandle>(0xDA8466A0, "DRS_GetBaseProfile");
        getGlobal = Bind<ProfileHandle>(0x617BFF9F, "DRS_GetCurrentGlobalProfile");
        getInfo = Bind<ProfileInfo>(0x61CD6FD6, "DRS_GetProfileInfo");
        createProfile = Bind<ProfileCreate>(0xCC176068, "DRS_CreateProfile");
        deleteProfile = Bind<ProfileAction>(0x17093206, "DRS_DeleteProfile");
        findApp = Bind<FindApp>(0xEEE566B2, "DRS_FindApplicationByName");
        findProfile = Bind<FindProfile>(0x7E4A9A0B, "DRS_FindProfileByName");
        createApp = Bind<CreateApp>(0x4347A9DE, "DRS_CreateApplication");
        getSetting = Bind<GetSetting>(0x73BF8338, "DRS_GetSetting");
        setSetting = Bind<SetSetting>(0x577DD202, "DRS_SetSetting");
        deleteSetting = Bind<DeleteSetting>(0xE4A26362, "DRS_DeleteProfileSetting");
        var enumGpus = Bind<EnumGpus>(0xE5AC921F, "EnumPhysicalGPUs");
        unload = Bind<LibraryAction>(0xD22BDD7E, "Unload");
        Check(initialize(), "Initialize");
        try
        {
            Check(enumGpus(new IntPtr[64], out uint gpuCount), "EnumPhysicalGPUs");
            if (gpuCount == 0) throw new InvalidOperationException("No NVIDIA GPU found.");
        }
        catch { unload(); throw; }
    }

    private static T Bind<T>(uint id, string name) where T : Delegate
    {
        IntPtr pointer = QueryInterface(id);
        if (pointer == IntPtr.Zero)
            throw new InvalidOperationException("The driver does not expose NvAPI_" + name + " (ID 0x" + id.ToString("X8") + ").");
        return Marshal.GetDelegateForFunctionPointer<T>(pointer);
    }

    private void Check(int code, string function)
    {
        if (code == 0) return;
        var text = new StringBuilder(64);
        string name = errorMessage(code, text) == 0 && text.Length > 0 ? text.ToString() : "NVAPI status";
        string explanation = "";
        switch (code)
        {
            case -2:
            case -6: explanation = " The NVIDIA driver or GPU is unavailable."; break;
            case -158:
            case -175: explanation = " The driver rejected the change. Check administrator permissions."; break;
        }
        throw new NvApiException("NvAPI_" + function + ": " + name + " (" + code + ")." + explanation);
    }

    public void Dispose()
    {
        Interlocked.Exchange(ref unload, null)?.Invoke();
    }

    public void InSession(Action<IProfileSession> work)
    {
        Check(create(out IntPtr handle), "DRS_CreateSession");
        bool completed = false;
        try
        {
            Check(load(handle), "DRS_LoadSettings");
            work(new Session(this, handle));
            completed = true;
        }
        finally
        {
            int code = destroy(handle);
            if (completed) Check(code, "DRS_DestroySession");
        }
    }

    private static uint Version<T>(uint number) where T : unmanaged => (uint)sizeof(T) | (number << 16);

    private static string StringFrom(char* chars)
    {
        int length = 0;
        while (length < UnicodeLength && chars[length] != '\0') length++;
        return new string(chars, 0, length);
    }

    private static void CopyString(string value, char* destination)
    {
        RequireLength(value);
        for (int i = 0; i < value.Length; i++) destination[i] = value[i];
        destination[value.Length] = '\0';
    }

    private static void RequireLength(string value)
    {
        if (value.Length >= UnicodeLength)
            throw new InvalidOperationException("The path or name exceeds the NVAPI limit of 2,047 characters.");
    }

    internal sealed class Session : IProfileSession
    {
        private readonly NvApi api;
        private readonly IntPtr handle;
        private IntPtr baseProfile, globalProfile;
        private bool globalProfilesLoaded;

        internal Session(NvApi api, IntPtr handle)
        {
            this.api = api;
            this.handle = handle;
        }

        public IntPtr Find(AppTarget target, out string binding)
        {
            RequireLength(target.Key);
            var name = new StringBuilder(target.Key, UnicodeLength);
            var app = new ApplicationV4 { Version = Version<ApplicationV4>(4) };
            int code = api.findApp(handle, name, out IntPtr profile, ref app);
            binding = "";
            if (code == ExecutableNotFound) return IntPtr.Zero;
            api.Check(code, "DRS_FindApplicationByName");
            binding = StringFrom(app.AppName);
            return profile;
        }

        public Profile Info(IntPtr profile)
        {
            var info = new Profile { Version = Version<Profile>(1) };
            api.Check(api.getInfo(handle, profile, ref info), "DRS_GetProfileInfo");
            return info;
        }

        public bool HasProfile(string name)
        {
            RequireLength(name);
            int code = api.findProfile(handle, new StringBuilder(name, UnicodeLength), out _);
            if (code == ProfileNotFound) return false;
            api.Check(code, "DRS_FindProfileByName");
            return true;
        }

        public Profile RequirePrivate(IntPtr profile)
        {
            var info = Info(profile);
            if (IsProtected(profile, info))
                throw new InvalidOperationException("Profile '" + info.Name +
                    "' is shared or predefined. A change could affect other applications.");
            return info;
        }

        public bool IsProtected(IntPtr profile, Profile info)
        {
            if (info.NumApps != 1 || info.IsPredefined != 0) return true;
            if (!globalProfilesLoaded)
            {
                api.Check(api.getBase(handle, out baseProfile), "DRS_GetBaseProfile");
                api.Check(api.getGlobal(handle, out globalProfile), "DRS_GetCurrentGlobalProfile");
                globalProfilesLoaded = true;
            }
            return profile == baseProfile || profile == globalProfile;
        }

        public IntPtr CreateFor(AppTarget target, out string binding)
        {
            string name = "NoVRR - " + target.Name;
            int code = ProfileNameInUse;
            IntPtr profile = IntPtr.Zero;
            for (int i = 1; i <= 99 && code == ProfileNameInUse; i++)
            {
                var info = new Profile { Version = Version<Profile>(1) };
                CopyString(i == 1 ? name : name + " (" + i + ")", info.ProfileName);
                code = api.createProfile(handle, ref info, out profile);
            }
            api.Check(code, "DRS_CreateProfile");
            var app = new ApplicationV4 { Version = Version<ApplicationV4>(4), Flags = target.IsPackaged ? 1u : 0u };
            CopyString(target.Key, app.AppName);
            CopyString(target.Name, app.FriendlyName);
            api.Check(api.createApp(handle, profile, ref app), "DRS_CreateApplication");
            if (Find(target, out binding) != profile)
                throw new InvalidOperationException("The driver did not confirm the link to the new profile.");
            return profile;
        }

        public uint? ReadLocal(IntPtr profile, uint id)
        {
            var setting = new Setting { Version = Version<Setting>(1) };
            int code = api.getSetting(handle, profile, id, ref setting);
            if (code == SettingNotFound) return null;
            api.Check(code, "DRS_GetSetting");
            if (setting.Type != 0) throw new InvalidOperationException("The driver returned a setting with a type other than DWORD.");
            // Inherited and predefined values reappear when a user override is deleted.
            return setting.Location == 0 && setting.IsCurrentPredefined == 0 ? (uint?)setting.Current.Dword : null;
        }

        public void Write(IntPtr profile, uint id, uint? value)
        {
            if (!value.HasValue)
            {
                int code = api.deleteSetting(handle, profile, id);
                if (code != SettingNotFound) api.Check(code, "DRS_DeleteProfileSetting");
                return;
            }
            var setting = new Setting { Version = Version<Setting>(1), Id = id };
            setting.Current.Dword = value.Value;
            api.Check(api.setSetting(handle, profile, ref setting), "DRS_SetSetting");
        }

        public void Delete(IntPtr profile) => api.Check(api.deleteProfile(handle, profile), "DRS_DeleteProfile");
        public void Commit() => api.Check(api.save(handle), "DRS_SaveSettings");
    }
}

internal static class Win
{
    private const uint QueryLimitedInformation = 0x1000;
    private const int InsufficientBuffer = 122;
    private static readonly HashSet<string> SystemProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "ApplicationFrameHost.exe", "csrss.exe", "ctfmon.exe", "dllhost.exe", "dwm.exe", "LogonUI.exe",
        "lsass.exe", "RuntimeBroker.exe", "SearchApp.exe", "SearchHost.exe", "services.exe", "ShellExperienceHost.exe",
        "sihost.exe", "smss.exe", "StartMenuExperienceHost.exe", "svchost.exe", "SystemSettings.exe", "taskhostw.exe",
        "TextInputHost.exe", "wininit.exe", "winlogon.exe", "explorer.exe"
    };

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, int pid);
    [DllImport("kernel32.dll", ExactSpelling = true)]
    internal static extern ushort SetThreadUILanguage(ushort language);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", EntryPoint = "QueryFullProcessImageNameW", CharSet = CharSet.Unicode,
        ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr process, uint flags, [Out] StringBuilder name, ref int size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackageFamilyName(IntPtr process, ref uint size, [Out] StringBuilder name);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int PackageFamilyNameFromFullName(string fullName, ref uint size, [Out] StringBuilder family);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetPackagesByPackageFamily(string family, ref uint count, IntPtr names, ref uint size, IntPtr buffer);

    private delegate bool WindowCallback(IntPtr window, IntPtr data);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr parent, WindowCallback callback, IntPtr data);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out int pid);
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")]
    private static extern int DwmGetColorizationColor(out uint color, out int opaque);
    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SetWindowTheme(IntPtr window, string subApp, string subId);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wparam, IntPtr lparam);
    [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
    private static extern IntPtr SendRect(IntPtr window, int message, IntPtr wparam, out NativeRect rectangle);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetClientRect(IntPtr window, out NativeRect rectangle);
    [DllImport("user32.dll")]
    private static extern IntPtr BeginPaint(IntPtr window, out PaintData paint);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EndPaint(IntPtr window, ref PaintData paint);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        internal int Left, Top, Right, Bottom;
        internal Rectangle Bounds => Rectangle.FromLTRB(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct PaintData
    {
        internal IntPtr Dc;
        internal int Erase;
        internal NativeRect Update;
        internal int Restore, Incremental;
        internal fixed byte Reserved[32];
    }

    internal static IntPtr ListHeaderHandle(IntPtr list) => SendMessage(list, 0x101F, IntPtr.Zero, IntPtr.Zero);

    internal static void PaintHeaderWindow(IntPtr handle, ListView list, Color background, Color border)
    {
        var dc = BeginPaint(handle, out var paint);
        try { DrawHeader(handle, dc, list, background, border); }
        finally { EndPaint(handle, ref paint); }
    }

    internal static void DrawHeader(IntPtr header, IntPtr dc, ListView list, Color background, Color border)
    {
        if (dc == IntPtr.Zero || !GetClientRect(header, out var client)) return;
        using (var graphics = Graphics.FromHdc(dc))
        using (var brush = new SolidBrush(background))
        using (var pen = new Pen(border))
        {
            graphics.FillRectangle(brush, client.Bounds);
            for (int i = 0; i < list.Columns.Count; i++)
            {
                if (SendRect(header, 0x1207, new IntPtr(i), out var column) == IntPtr.Zero) continue;
                graphics.DrawLine(pen, column.Right - 1, column.Top + 4, column.Right - 1, column.Bottom - 4);
                if (column.Right - column.Left <= 14) continue;
                TextRenderer.DrawText(graphics, list.Columns[i].Text, list.Font, Rectangle.Inflate(column.Bounds, -7, 0),
                    list.ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
            graphics.DrawLine(pen, client.Left, client.Bottom - 1, client.Right, client.Bottom - 1);
        }
    }

    internal static IEnumerable<AppRow> ScanApps()
    {
        int ownPid, ownSession;
        using (var self = Process.GetCurrentProcess()) { ownPid = self.Id; ownSession = self.SessionId; }
        var processes = Process.GetProcesses();
        try
        {
            var rows = new HashSet<int>();
            foreach (var process in processes)
            {
                AppRow row;
                try
                {
                    int pid = process.Id;
                    if (pid == ownPid || process.SessionId != ownSession) continue;
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero || !IsWindowVisible(window)) continue;
                    string title = process.MainWindowTitle.Trim();
                    if (title.Length == 0) continue;
                    var target = ReadTarget(pid);
                    if (target == null) continue;
                    if (AppTarget.Comparer.Equals(target.Name, "ApplicationFrameHost.exe"))
                        target = ReadFrameTarget(window, pid, out pid);
                    if (target == null || SystemProcesses.Contains(target.Name) || !rows.Add(pid)) continue;
                    row = new AppRow { Target = target, Title = title, Pid = pid };
                }
                catch (InvalidOperationException) { continue; }
                catch (System.ComponentModel.Win32Exception) { continue; }
                yield return row;
            }
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }
    }

    private static AppTarget ReadFrameTarget(IntPtr window, int hostPid, out int pid)
    {
        AppTarget target = null;
        int appPid = hostPid;
        EnumChildWindows(window, (child, _) =>
        {
            GetWindowThreadProcessId(child, out int candidate);
            if (candidate == 0 || candidate == hostPid || !IsWindowVisible(child)) return true;
            var app = ReadTarget(candidate);
            if (app == null || !app.IsPackaged) return true;
            target = app;
            appPid = candidate;
            return false;
        }, IntPtr.Zero);
        pid = appPid;
        return target;
    }

    private static AppTarget ReadTarget(int pid)
    {
        IntPtr handle = OpenProcess(QueryLimitedInformation, false, pid);
        if (handle == IntPtr.Zero) return null;
        try
        {
            int size = 512;
            var path = new StringBuilder(size);
            if (!QueryFullProcessImageName(handle, 0, path, ref size))
            {
                if (Marshal.GetLastWin32Error() != InsufficientBuffer) return null;
                size = 32768;
                path.EnsureCapacity(size);
                if (!QueryFullProcessImageName(handle, 0, path, ref size)) return null;
            }
            uint length = 128;
            var family = new StringBuilder((int)length);
            string image = path.ToString();
            return new AppTarget
            {
                Path = image, Name = Path.GetFileName(image),
                Package = GetPackageFamilyName(handle, ref length, family) == 0 ? family.ToString() : null
            };
        }
        finally { CloseHandle(handle); }
    }

    internal static AppTarget TargetFromFile(string path)
    {
        string package = null;
        for (var folder = new DirectoryInfo(Path.GetDirectoryName(path)); folder?.Parent != null; folder = folder.Parent)
        {
            if (!AppTarget.Comparer.Equals(folder.Parent.Name, "WindowsApps")) continue;
            uint length = 128;
            var family = new StringBuilder((int)length);
            if (PackageFamilyNameFromFullName(folder.Name, ref length, family) == 0) package = family.ToString();
            break;
        }
        return new AppTarget { Name = Path.GetFileName(path), Path = path, Package = package };
    }

    internal static bool TargetExists(AppTarget target)
    {
        if (target.IsPackaged)
        {
            uint count = 0, size = 0;
            int code = GetPackagesByPackageFamily(target.Package, ref count, IntPtr.Zero, ref size, IntPtr.Zero);
            if (code == 0 || code == InsufficientBuffer) return count > 0;
            throw new InvalidOperationException("Could not verify the Windows package (code " + code + ").");
        }
        try { return (File.GetAttributes(target.Path) & FileAttributes.Directory) == 0; }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
    }

    internal static bool IsDarkTheme() => Equals(Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1), 0);

    internal static Color Accent()
    {
        if (DwmGetColorizationColor(out uint color, out _) != 0) return SystemColors.Highlight;
        return Color.FromArgb((int)((color >> 16) & 255), (int)((color >> 8) & 255), (int)(color & 255));
    }

    internal static void StyleWindow(IntPtr window, bool dark, bool contrast)
    {
        int value = dark ? 1 : 0;
        if (DwmSetWindowAttribute(window, 20, ref value, sizeof(int)) != 0)
            DwmSetWindowAttribute(window, 19, ref value, sizeof(int));
        int round = 2;
        DwmSetWindowAttribute(window, 33, ref round, sizeof(int));
        int caption = dark && !contrast ? 0x202020 : -1;
        int foreground = dark && !contrast ? 0xF1F1F1 : -1;
        DwmSetWindowAttribute(window, 35, ref caption, sizeof(int));
        DwmSetWindowAttribute(window, 36, ref foreground, sizeof(int));
    }

    internal static void StyleList(IntPtr window, bool dark, bool contrast)
    {
        SetWindowTheme(window, contrast ? null : dark ? "DarkMode_Explorer" : "Explorer", null);
        var doubleBuffer = new IntPtr(0x00010000);
        SendMessage(window, 0x1036, doubleBuffer, doubleBuffer);
    }
}
