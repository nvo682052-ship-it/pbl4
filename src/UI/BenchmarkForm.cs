using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace pbl4.UI;

internal sealed class BenchmarkForm : Form
{
    private readonly ComboBox method = Choices("Tất cả", "A • Tuần tự", "B • Thread", "C • Pool", "D • Pool + async");
    private readonly ComboBox workers = Choices("1,2,4,8", "1", "2", "4", "8");
    private readonly ComboBox size = Choices("150MB", "2GB");
    private readonly ComboBox mode = Choices("Giới hạn", "Không giới hạn");
    private readonly ComboBox pool = Choices("windows", "managed");
    private readonly NumericUpDown depth = new() { Minimum = 1, Maximum = 8, Value = 8 };
    private readonly NumericUpDown runs = new() { Minimum = 1, Maximum = 100, Value = 5 };
    private readonly NumericUpDown per = new() { Maximum = 10000, Value = 8 };
    private readonly NumericUpDown total = new() { Maximum = 10000, Value = 36 };
    private readonly Label status = new() { AutoSize = true, Text = "A luôn chạy 1 worker. Chọn A hoặc Tất cả để có mốc tăng tốc." };
    private readonly Button start = new() { Text = "Chạy thực nghiệm", AutoSize = true };
    private readonly Button stop = new() { Text = "Dừng", AutoSize = true, Enabled = false };
    private readonly Button export = new() { Text = "Xuất CSV và HTML…", AutoSize = true, Enabled = false };
    private readonly DataGridView table = new()
    {
        Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, RowHeadersVisible = false,
        AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.AllCells
    };
    private Process? runner;
    private string folder = "";
    private bool stopping;

    public BenchmarkForm()
    {
        Text = "PBL4 • So sánh phương pháp tải HTTP";
        Size = new Size(1140, 620);
        MinimumSize = new Size(850, 480);
        StartPosition = FormStartPosition.CenterParent;
        var options = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(8) };
        void Add(string title, Control input, int width)
        {
            var group = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
            input.Width = width;
            group.Controls.Add(new Label { Text = title, AutoSize = true });
            group.Controls.Add(input);
            options.Controls.Add(group);
        }
        Add("Phương pháp", method, 154);
        Add("Worker", workers, 86);
        Add("Tệp", size, 82);
        Add("Máy chủ", mode, 126);
        Add("MB/s mỗi GET", per, 91);
        Add("MB/s tổng", total, 82);
        Add("Thread pool", pool, 96);
        Add("Ghi tối đa D", depth, 80);
        Add("Số lần", runs, 64);
        var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(8) };
        actions.Controls.AddRange([start, stop, export, status]);
        foreach (string header in new[] { "PP", "Worker", "n", "Giây TB", "SD (s)", "MB/s", "CPU %", "WS MiB",
            "Đỉnh MiB", "Thread", "HTTP", "Ghi", "Tăng tốc", "Giảm %" })
            table.Columns.Add(header, header);
        foreach (DataGridViewColumn column in table.Columns)
            column.SortMode = DataGridViewColumnSortMode.NotSortable;
        Controls.Add(table);
        Controls.Add(actions);
        Controls.Add(options);
        mode.SelectedIndexChanged += (_, _) => per.Enabled = total.Enabled = mode.SelectedIndex == 0;
        method.SelectedIndexChanged += (_, _) =>
        {
            workers.Enabled = method.SelectedIndex != 1;
            if (!workers.Enabled) workers.SelectedIndex = 1;
        };
        start.Click += async (_, _) =>
        {
            options.Enabled = start.Enabled = export.Enabled = false;
            stop.Enabled = true;
            table.Rows.Clear();
            try { await RunAsync(); }
            catch (Exception ex)
            {
                if (runner is { HasExited: false }) stop.PerformClick();
                status.Text = "Lỗi: " + ex.Message;
            }
            finally
            {
                runner?.Dispose();
                runner = null;
                options.Enabled = start.Enabled = true;
                stop.Enabled = false;
                export.Enabled = File.Exists(Path.Combine(folder, "summary.csv"));
            }
        };
        stop.Click += (_, _) =>
        {
            stopping = true;
            try { if (runner is { HasExited: false }) runner.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // Tiến trình vừa hoàn tất.
        };
        FormClosing += (_, e) =>
        {
            if (runner == null) return;
            e.Cancel = true;
            stop.PerformClick();
        };
        export.Click += (_, _) => Export();
    }

    private static ComboBox Choices(params string[] items)
    {
        var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
        combo.Items.AddRange(items);
        combo.SelectedIndex = 0;
        return combo;
    }

    private async Task RunAsync()
    {
        stopping = false;
        folder = Path.GetFullPath(Path.Combine("benchmark-results", Guid.NewGuid().ToString("N")));
        var info = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
            RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8
        };
        string selection = method.SelectedIndex == 0 ? "A,B,C,D" : method.Text[..1];
        foreach (var arg in new[] { Path.Combine(AppContext.BaseDirectory, "pbl4.Benchmark.dll"), "--demo", size.Text,
            folder, "--methods", selection, "--workers", workers.Text, "--runs", runs.Value.ToString(),
            "--depth", depth.Value.ToString(), "--pool", pool.Text, "--per-request", ((long)per.Value * 1000000).ToString(),
            "--total", ((long)total.Value * 1000000).ToString() })
            info.ArgumentList.Add(arg);
        if (mode.SelectedIndex == 1) info.ArgumentList.Add("--unlimited");
        status.Text = "Đang khởi động máy chủ…";
        runner = Process.Start(info)!;
        var errors = runner.StandardError.ReadToEndAsync();
        while (await runner.StandardOutput.ReadLineAsync() is { } line)
        {
            if (line.StartsWith("Run ")) status.Text = line;
            if (line.StartsWith("RESULT ")) await RefreshResultsAsync();
        }
        await runner.WaitForExitAsync();
        var message = await errors;
        status.Text = stopping ? "Đã dừng." : runner.ExitCode == 0 ? "Hoàn tất • SHA-256 khớp." : "Lỗi: " + message.Trim();
    }

    private async Task RefreshResultsAsync()
    {
        var lines = await File.ReadAllLinesAsync(Path.Combine(folder, "summary.csv"));
        table.Rows.Clear();
        foreach (var line in lines.Skip(1))
        {
            var fields = line.Split(',');
            table.Rows.Add(new[] { 0, 1, 2, 3, 4, 5, 7, 9, 11, 13, 17, 19, 21, 22 }
                .Select(i => i < 3 ? fields[i] : fields[i] == "" ? "—" :
                    double.Parse(fields[i], CultureInfo.InvariantCulture).ToString("F2")).Cast<object>().ToArray());
        }
    }

    private void Export()
    {
        using var dialog = new FolderBrowserDialog { Description = "Chọn thư mục lưu báo cáo" };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            string dest = Path.Combine(dialog.SelectedPath, $"PBL4-{DateTime.Now:yyyyMMdd-HHmmss-fff}");
            Directory.CreateDirectory(dest);
            foreach (var file in new[] { "benchmark.csv", "summary.csv", "benchmark-chart.html" })
                File.Copy(Path.Combine(folder, file), Path.Combine(dest, file), false);
            status.Text = "Đã xuất: " + dest;
        }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "Lỗi xuất kết quả"); }
    }
}
