namespace pbl4.UI;

internal sealed class QueueDownloadDialog : Form
{
    private readonly TextBox _links = new() { Multiline = true, ScrollBars = ScrollBars.Vertical, WordWrap = false, Dock = DockStyle.Fill };
    private readonly TextBox _folder = new() { Dock = DockStyle.Fill };
    private readonly NumericUpDown _workers = new() { Minimum = 1, Maximum = 8, Width = 64 };
    private readonly NumericUpDown _minutes = new() { Minimum = 0, Maximum = 10080, Width = 80 };
    private readonly NumericUpDown _seconds = new() { Minimum = 0, Maximum = 59, Width = 55 };

    public IReadOnlyList<Uri> Urls { get; private set; } = [];
    public string OutputFolder => Path.GetFullPath(_folder.Text.Trim());
    public int WorkerCount => (int)_workers.Value;
    public TimeSpan Delay => TimeSpan.FromMinutes((int)_minutes.Value) + TimeSpan.FromSeconds((int)_seconds.Value);

    public QueueDownloadDialog(string folder, int workers)
    {
        Text = "Tải theo hàng đợi";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(600, 390);
        MinimumSize = new Size(530, 380);
        MinimizeBox = false;
        MaximizeBox = false;
        _folder.Text = folder;
        _workers.Value = workers;

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(12) };
        for (var i = 0; i < layout.RowCount; i++)
            layout.RowStyles.Add(i == 1 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
        Controls.Add(layout);
        layout.Controls.Add(new Label { Text = "Link tải theo thứ tự, mỗi dòng một URL HTTP/HTTPS", AutoSize = true }, 0, 0);
        layout.Controls.Add(_links, 0, 1);
        layout.Controls.Add(new Label { Text = "Thư mục lưu", AutoSize = true }, 0, 2);

        var folderRow = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Fill, AutoSize = true };
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        var browse = new Button { Text = "Chọn…", AutoSize = true };
        browse.Click += (_, _) =>
        {
            using var dialog = new FolderBrowserDialog { SelectedPath = _folder.Text };
            if (dialog.ShowDialog(this) == DialogResult.OK) _folder.Text = dialog.SelectedPath;
        };
        folderRow.Controls.Add(_folder, 0, 0);
        folderRow.Controls.Add(browse, 1, 0);
        layout.Controls.Add(folderRow, 0, 3);

        var options = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill };
        options.Controls.Add(new Label { Text = "Worker mỗi tệp", AutoSize = true, Anchor = AnchorStyles.Left });
        options.Controls.Add(_workers);
        options.Controls.Add(new Label { Text = "Bắt đầu sau", AutoSize = true, Anchor = AnchorStyles.Left });
        options.Controls.Add(_minutes);
        options.Controls.Add(new Label { Text = "phút", AutoSize = true, Anchor = AnchorStyles.Left });
        options.Controls.Add(_seconds);
        options.Controls.Add(new Label { Text = "giây", AutoSize = true, Anchor = AnchorStyles.Left });
        layout.Controls.Add(options, 0, 4);
        layout.Controls.Add(new Label { Text = "Đặt cả hai ô bằng 0 để tải ngay khi đến lượt. Giữ ứng dụng mở để chạy hàng đợi.", AutoSize = true }, 0, 5);
        var actions = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft };
        var submit = new Button { Text = "Thêm vào hàng đợi", AutoSize = true };
        submit.Click += (_, _) => Submit();
        var close = new Button { Text = "Đóng", AutoSize = true, DialogResult = DialogResult.Cancel };
        actions.Controls.Add(submit);
        actions.Controls.Add(close);
        layout.Controls.Add(actions, 0, 6);
        CancelButton = close;
        _links.AcceptsReturn = true;
        ActiveControl = _links;
    }

    private void Submit()
    {
        var urls = new List<Uri>();
        var lines = _links.Lines;
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (!Uri.TryCreate(line, UriKind.Absolute, out var url) ||
                url.Scheme is not ("http" or "https") || string.IsNullOrEmpty(url.Host) || line.Any(char.IsWhiteSpace))
            {
                MessageBox.Show(this, $"Kiểm tra link ở dòng {i + 1}. Mỗi dòng cần một URL HTTP hoặc HTTPS.", Text);
                _links.Focus();
                _links.Select(_links.GetFirstCharIndexFromLine(i), lines[i].Length);
                return;
            }
            urls.Add(url);
        }
        if (urls.Count == 0)
        {
            MessageBox.Show(this, "Hãy nhập ít nhất một link tải.", Text);
            _links.Focus();
            return;
        }
        try
        {
            Directory.CreateDirectory(OutputFolder);
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or NotSupportedException)
        {
            MessageBox.Show(this, $"Không thể dùng thư mục lưu. {ex.Message}", Text);
            _folder.Focus();
            return;
        }
        Urls = urls;
        DialogResult = DialogResult.OK;
    }
}
