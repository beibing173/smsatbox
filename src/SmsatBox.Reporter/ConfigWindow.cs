#if WINDOWS
using System.Drawing;
using System.Windows.Forms;

namespace SmsatBox.Reporter;

/// <summary>
/// Windows 上报端的配置窗口。
///
/// 上报端默认是命令行的，但普通用户不会用命令行。
/// 直接双击时（没传 --server）弹出这个窗口：
///   · 选串口
///   · 填上报地址
///   · 填设备令牌
///   · 保存后自动开始上报，配置写进 reporter.json
///
/// 用 WinForms 实现 —— 比手写 Win32 可靠得多，
/// 而且 .NET 自带，不增加外部依赖。
/// </summary>
internal static class ConfigWindow
{
    /// <summary>
    /// 弹出配置窗口。用户点保存返回配置，取消返回 null。
    /// </summary>
    public static ReporterConfig? Show(ReporterConfig current)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetHighDpiMode(HighDpiMode.SystemAware);

        using var form = new Form
        {
            Text = "SMSATBOX 上报端 - 配置",
            Size = new Size(560, 440),
            StartPosition = FormStartPosition.CenterScreen,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            BackColor = Color.FromArgb(248, 250, 253),
            Font = new Font("Microsoft YaHei UI", 9f)
        };

        // ---- 顶部说明 ----
        var tip = new Label
        {
            Text = "这个程序只负责把模组收到的短信和来电上报给中心服务端。\n" +
                   "填好下面的信息，点保存就会开始工作。",
            Location = new Point(20, 15),
            Size = new Size(505, 42),
            ForeColor = Color.FromArgb(90, 100, 115)
        };
        form.Controls.Add(tip);

        // ---- 串口 ----
        form.Controls.Add(Label("串口", 20, 72));

        var cboPort = new ComboBox
        {
            Location = new Point(110, 69),
            Size = new Size(410, 26),
            DropDownStyle = ComboBoxStyle.DropDownList
        };
        FillPorts(cboPort, current.SerialPort);
        form.Controls.Add(cboPort);

        // ---- 上报地址 ----
        form.Controls.Add(Label("上报地址", 20, 112));

        var txtUrl = new TextBox
        {
            Location = new Point(110, 109),
            Size = new Size(410, 26),
            Text = current.ServerUrl
        };
        form.Controls.Add(txtUrl);

        form.Controls.Add(Hint("例如 http://1.2.3.4:8080", 110, 136));

        // ---- 设备令牌 ----
        form.Controls.Add(Label("设备令牌", 20, 172));

        var txtToken = new TextBox
        {
            Location = new Point(110, 169),
            Size = new Size(410, 26),
            Text = current.DeviceToken
        };
        form.Controls.Add(txtToken);

        form.Controls.Add(Hint("服务端的设备列表里能看到这个令牌", 110, 196));

        // ---- 设备名 ----
        form.Controls.Add(Label("设备名称", 20, 232));

        var txtName = new TextBox
        {
            Location = new Point(110, 229),
            Size = new Size(410, 26),
            Text = string.IsNullOrWhiteSpace(current.DeviceName) ? "SMSATBOX" : current.DeviceName
        };
        form.Controls.Add(txtName);

        // ---- 状态 ----
        var lblStatus = new Label
        {
            Location = new Point(20, 272),
            Size = new Size(505, 40),
            ForeColor = Color.FromArgb(90, 100, 115)
        };
        form.Controls.Add(lblStatus);

        // ---- 按钮 ----
        var btnTest = new Button
        {
            Text = "测试连接",
            Location = new Point(20, 330),
            Size = new Size(110, 34)
        };
        form.Controls.Add(btnTest);

        var btnCancel = new Button
        {
            Text = "取消",
            Location = new Point(320, 330),
            Size = new Size(90, 34),
            DialogResult = DialogResult.Cancel
        };
        form.Controls.Add(btnCancel);

        var btnSave = new Button
        {
            Text = "保存并启动",
            Location = new Point(420, 330),
            Size = new Size(105, 34),
            BackColor = Color.FromArgb(76, 141, 255),
            ForeColor = Color.White,
            FlatStyle = FlatStyle.Flat
        };
        btnSave.FlatAppearance.BorderSize = 0;
        form.Controls.Add(btnSave);

        form.AcceptButton = btnSave;
        form.CancelButton = btnCancel;

        ReporterConfig? result = null;

        // ---- 测试连接 ----
        btnTest.Click += (_, _) =>
        {
            var url = txtUrl.Text.Trim();

            if (string.IsNullOrWhiteSpace(url))
            {
                lblStatus.ForeColor = Color.FromArgb(220, 60, 60);
                lblStatus.Text = "✗ 先填上报地址";
                return;
            }

            btnTest.Enabled = false;
            lblStatus.ForeColor = Color.FromArgb(90, 100, 115);
            lblStatus.Text = "正在测试连接…";

            Task.Run(() =>
            {
                string msg;

                try
                {
                    using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
                    var target = url.TrimEnd('/') + "/api/v1/version";

                    using var req = new HttpRequestMessage(HttpMethod.Get, target);

                    var token = txtToken.Text.Trim();
                    if (!string.IsNullOrEmpty(token))
                        req.Headers.TryAddWithoutValidation("X-Device-Token", token);

                    using var resp = http.Send(req);
                    var body = new StreamReader(resp.Content.ReadAsStream()).ReadToEnd();

                    msg = resp.IsSuccessStatusCode
                        ? $"✓ 连接成功（{Truncate(body, 60)}）"
                        : $"✗ 服务端返回 {(int)resp.StatusCode}";
                }
                catch (Exception ex)
                {
                    msg = "✗ " + ex.Message;
                }

                form.Invoke(new Action(() =>
                {
                    lblStatus.Text = msg;
                    lblStatus.ForeColor = msg.StartsWith("✓")
                        ? Color.FromArgb(40, 160, 90)
                        : Color.FromArgb(220, 60, 60);
                    btnTest.Enabled = true;
                }));
            });
        };

        // ---- 保存 ----
        btnSave.Click += (_, _) =>
        {
            var port = cboPort.SelectedItem?.ToString() ?? "";
            var url = txtUrl.Text.Trim();
            var token = txtToken.Text.Trim();
            var name = txtName.Text.Trim();

            if (port.StartsWith("("))
            {
                lblStatus.ForeColor = Color.FromArgb(220, 60, 60);
                lblStatus.Text = "✗ 没检测到串口，请确认模组已插好";
                return;
            }

            if (string.IsNullOrWhiteSpace(url))
            {
                lblStatus.ForeColor = Color.FromArgb(220, 60, 60);
                lblStatus.Text = "✗ 上报地址不能为空";
                return;
            }

            if (!url.StartsWith("http://") && !url.StartsWith("https://"))
            {
                lblStatus.ForeColor = Color.FromArgb(220, 60, 60);
                lblStatus.Text = "✗ 地址要以 http:// 或 https:// 开头";
                return;
            }

            result = new ReporterConfig
            {
                DeviceName = string.IsNullOrWhiteSpace(name) ? "SMSATBOX" : name,
                SerialPort = port,
                ServerUrl = url,
                DeviceToken = token
            };

            form.Close();
        };

        Application.Run(form);

        return result;
    }

    private static Label Label(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        Size = new Size(100, 20),
        TextAlign = ContentAlignment.MiddleLeft
    };

    private static Label Hint(string text, int x, int y) => new()
    {
        Text = text,
        Location = new Point(x, y),
        Size = new Size(410, 18),
        ForeColor = Color.FromArgb(150, 158, 170),
        Font = new Font("Microsoft YaHei UI", 8f)
    };

    private static void FillPorts(ComboBox cbo, string current)
    {
        var ports = new List<string>();

        try
        {
            ports.AddRange(System.IO.Ports.SerialPort.GetPortNames().OrderBy(x => x));
        }
        catch { }

        if (ports.Count == 0)
        {
            cbo.Items.Add("(未检测到串口)");
            cbo.SelectedIndex = 0;
            return;
        }

        foreach (var p in ports) cbo.Items.Add(p);

        var idx = ports.IndexOf(current);
        cbo.SelectedIndex = idx >= 0 ? idx : 0;
    }

    private static string Truncate(string s, int n)
        => s.Length <= n ? s : s[..n] + "…";
}
#endif
