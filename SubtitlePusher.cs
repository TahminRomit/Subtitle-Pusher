using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class Program
{
    [DllImport("user32.dll")]
    private static extern bool SetProcessDPIAware();

    [STAThread]
    private static void Main()
    {
        SetProcessDPIAware();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new MainForm());
    }
}

internal sealed class AdbResult
{
    public int ExitCode;
    public string Output = "";
    public string Error = "";
}

internal sealed class PushItem
{
    public string LocalPath;
    public string DisplayName;
}

internal static class AdbUtil
{
    public static async Task<AdbResult> RunAsync(string adbExe, string arguments, int timeoutMs)
    {
        AdbResult result = new AdbResult();
        ProcessStartInfo psi = new ProcessStartInfo(adbExe, arguments);
        psi.UseShellExecute = false;
        psi.RedirectStandardOutput = true;
        psi.RedirectStandardError = true;
        psi.CreateNoWindow = true;
        psi.StandardOutputEncoding = Encoding.UTF8;
        psi.StandardErrorEncoding = Encoding.UTF8;

        using (Process p = new Process())
        {
            p.StartInfo = psi;
            try
            {
                p.Start();
            }
            catch (Win32Exception ex)
            {
                result.ExitCode = -1;
                result.Error = "Could not run adb (" + adbExe + "). (" + ex.Message + ")";
                return result;
            }

            Task<string> outTask = p.StandardOutput.ReadToEndAsync();
            Task<string> errTask = p.StandardError.ReadToEndAsync();

            bool exited = await Task.Run(() => p.WaitForExit(timeoutMs));
            if (!exited)
            {
                try { p.Kill(); } catch { }
                result.ExitCode = -1;
                result.Error = "adb timed out after " + (timeoutMs / 1000) + " seconds.";
                return result;
            }

            result.ExitCode = p.ExitCode;
            result.Output = (await outTask).Trim();
            result.Error = (await errTask).Trim();
            return result;
        }
    }

    public static string Quote(string value)
    {
        return "\"" + value + "\"";
    }

    public static string ShellQuoteSingle(string value)
    {
        return "'" + value.Replace("'", "'\\''") + "'";
    }

    public static string Combined(AdbResult result)
    {
        if (result.Error.Length > 0 && result.Output.Length > 0)
        {
            return result.Error + "\n" + result.Output;
        }
        return result.Error.Length > 0 ? result.Error : result.Output;
    }

    public static string OneLine(string text)
    {
        if (text == null)
        {
            return "";
        }
        string collapsed = Regex.Replace(text.Trim(), @"\s+", " ");
        if (collapsed.Length > 220)
        {
            collapsed = collapsed.Substring(0, 220) + "\u2026";
        }
        return collapsed;
    }

    public static bool HasErrorText(string text)
    {
        return Regex.IsMatch(text ?? "", @"(?i)\b(error|failed|denied|cannot|no such file|not found|read-only)\b");
    }

    public static string ParseConnectedSerial(string text)
    {
        Match match = Regex.Match(text ?? "", @"connected to\s+([\w.\-]+:\d+)", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value : null;
    }

    public static string SanitizeFileName(string name)
    {
        char[] invalid = Path.GetInvalidFileNameChars();
        StringBuilder sb = new StringBuilder(name.Length);
        foreach (char c in name)
        {
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        }
        string cleaned = sb.ToString().Trim();
        if (cleaned.Length == 0 || cleaned == "." || cleaned == "..")
        {
            cleaned = "file";
        }
        return cleaned;
    }
}

internal sealed class AppSettings
{
    public string TvHost = "192.168.0.3";
    public string RemoteDir = "/storage/emulated/0/subtitles";
    public string AdbPath = "";

    private static string FilePath
    {
        get
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "SubtitlePusher",
                "settings.ini");
        }
    }

    public static AppSettings Load()
    {
        AppSettings result = new AppSettings();
        try
        {
            if (File.Exists(FilePath))
            {
                foreach (string raw in File.ReadAllLines(FilePath))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                    {
                        continue;
                    }
                    int eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }
                    string key = line.Substring(0, eq).Trim().ToLowerInvariant();
                    string value = line.Substring(eq + 1).Trim();
                    if (key == "tv" && value.Length > 0)
                    {
                        result.TvHost = value;
                    }
                    else if (key == "remote" && value.Length > 0)
                    {
                        result.RemoteDir = NormalizeDir(value);
                    }
                    else if (key == "adb")
                    {
                        result.AdbPath = value;
                    }
                }
            }
        }
        catch
        {
        }
        return result;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
            File.WriteAllLines(FilePath, new string[]
            {
                "tv=" + TvHost,
                "remote=" + RemoteDir,
                "adb=" + AdbPath
            }, new UTF8Encoding(false));
        }
        catch
        {
        }
    }

    public static string NormalizeDir(string value)
    {
        string dir = value.Trim().Replace('\\', '/');
        if (!dir.StartsWith("/"))
        {
            dir = "/" + dir;
        }
        dir = dir.TrimEnd('/');
        if (dir.Length == 0)
        {
            dir = "/";
        }
        return dir;
    }
}

internal sealed class SettingsForm : Form
{
    private TextBox ipBox;
    private TextBox folderBox;
    private TextBox adbBox;

    private string resultTvHost = "";
    private string resultRemoteDir = "";
    private string resultAdbPath = "";

    public string ResultTvHost { get { return resultTvHost; } }
    public string ResultRemoteDir { get { return resultRemoteDir; } }
    public string ResultAdbPath { get { return resultAdbPath; } }

    public SettingsForm(string tvHost, string remoteDir, string adbPath)
    {
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "Settings";
        ClientSize = new Size(420, 228);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9f);

        Label ipLabel = new Label();
        ipLabel.AutoSize = true;
        ipLabel.Location = new Point(16, 14);
        ipLabel.Text = "TV IP address (add :port if it is not 5555):";

        ipBox = new TextBox();
        ipBox.Location = new Point(16, 34);
        ipBox.Size = new Size(388, 23);
        ipBox.Text = tvHost;

        Label folderLabel = new Label();
        folderLabel.AutoSize = true;
        folderLabel.Location = new Point(16, 66);
        folderLabel.Text = "Folder on the TV to send subtitles to:";

        folderBox = new TextBox();
        folderBox.Location = new Point(16, 86);
        folderBox.Size = new Size(388, 23);
        folderBox.Text = remoteDir;

        Label adbLabel = new Label();
        adbLabel.AutoSize = true;
        adbLabel.Location = new Point(16, 118);
        adbLabel.Text = "ADB path (leave empty to use adb from PATH):";

        adbBox = new TextBox();
        adbBox.Location = new Point(16, 138);
        adbBox.Size = new Size(300, 23);
        adbBox.Text = adbPath;

        Button browseButton = new Button();
        browseButton.Text = "Browse\u2026";
        browseButton.Location = new Point(324, 137);
        browseButton.Size = new Size(80, 25);
        browseButton.Click += BrowseButton_Click;

        Button saveButton = new Button();
        saveButton.Text = "Save";
        saveButton.Location = new Point(248, 188);
        saveButton.Size = new Size(80, 28);
        saveButton.Click += SaveButton_Click;

        Button cancelButton = new Button();
        cancelButton.Text = "Cancel";
        cancelButton.Location = new Point(336, 188);
        cancelButton.Size = new Size(68, 28);
        cancelButton.DialogResult = DialogResult.Cancel;

        Controls.Add(ipLabel);
        Controls.Add(ipBox);
        Controls.Add(folderLabel);
        Controls.Add(folderBox);
        Controls.Add(adbLabel);
        Controls.Add(adbBox);
        Controls.Add(browseButton);
        Controls.Add(saveButton);
        Controls.Add(cancelButton);

        AcceptButton = saveButton;
        CancelButton = cancelButton;
    }

    private void BrowseButton_Click(object sender, EventArgs e)
    {
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "Select adb.exe";
            dialog.Filter = "adb.exe|adb.exe|Programs (*.exe)|*.exe|All files (*.*)|*.*";
            string current = adbBox.Text.Trim().Trim('"');
            try
            {
                if (current.Length > 0)
                {
                    string directory = Path.GetDirectoryName(current);
                    if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
                    {
                        dialog.InitialDirectory = directory;
                    }
                }
            }
            catch
            {
            }
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                adbBox.Text = dialog.FileName;
            }
        }
    }

    private void SaveButton_Click(object sender, EventArgs e)
    {
        string ip = ipBox.Text.Trim();
        if (ip.Length == 0)
        {
            MessageBox.Show(this, "Please enter the TV IP address.", "Settings",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            ipBox.Focus();
            return;
        }

        string folder = folderBox.Text.Trim();
        if (folder.Length == 0)
        {
            MessageBox.Show(this, "Please enter the folder on the TV.", "Settings",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            folderBox.Focus();
            return;
        }
        folder = AppSettings.NormalizeDir(folder);

        string adb = adbBox.Text.Trim().Trim('"');
        if (adb.Length > 0)
        {
            if (Directory.Exists(adb))
            {
                string inDirectory = Path.Combine(adb, "adb.exe");
                if (File.Exists(inDirectory))
                {
                    adb = inDirectory;
                }
            }
            bool looksLikePath = adb.IndexOf('\\') >= 0 || adb.IndexOf('/') >= 0 || adb.IndexOf(':') >= 0;
            if (looksLikePath && !File.Exists(adb))
            {
                MessageBox.Show(this,
                    "ADB was not found at:\n" + adb + "\n\nLeave the box empty to use adb from PATH.",
                    "Settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                adbBox.Focus();
                return;
            }
        }

        resultTvHost = ip;
        resultRemoteDir = folder;
        resultAdbPath = adb;
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class RenameForm : Form
{
    private TextBox nameBox;

    public string NewName { get { return nameBox.Text.Trim(); } }

    public RenameForm(string currentName)
    {
        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "Rename";
        ClientSize = new Size(360, 120);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9f);

        Label label = new Label();
        label.AutoSize = true;
        label.Location = new Point(14, 14);
        label.Text = "New file name:";

        nameBox = new TextBox();
        nameBox.Location = new Point(14, 36);
        nameBox.Size = new Size(332, 23);
        nameBox.Text = currentName;
        int selectLength = Path.GetFileNameWithoutExtension(currentName).Length;
        if (selectLength > 0)
        {
            nameBox.Select(0, selectLength);
        }

        Button okButton = new Button();
        okButton.Text = "OK";
        okButton.Location = new Point(184, 78);
        okButton.Size = new Size(78, 28);
        okButton.Click += OkButton_Click;

        Button cancelButton = new Button();
        cancelButton.Text = "Cancel";
        cancelButton.Location = new Point(268, 78);
        cancelButton.Size = new Size(78, 28);
        cancelButton.DialogResult = DialogResult.Cancel;

        Controls.Add(label);
        Controls.Add(nameBox);
        Controls.Add(okButton);
        Controls.Add(cancelButton);

        AcceptButton = okButton;
        CancelButton = cancelButton;
    }

    private void OkButton_Click(object sender, EventArgs e)
    {
        string name = nameBox.Text.Trim();
        if (name.Length == 0)
        {
            MessageBox.Show(this, "Please enter a name.", "Rename",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            nameBox.Focus();
            return;
        }
        if (name == "." || name == ".." || name.IndexOf('/') >= 0 || name.IndexOf('\\') >= 0 || name.IndexOf('"') >= 0)
        {
            MessageBox.Show(this, "The name cannot contain / \\ or \" characters.", "Rename",
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            nameBox.Focus();
            return;
        }
        foreach (char c in name)
        {
            if (c < 32)
            {
                MessageBox.Show(this, "The name contains invalid characters.", "Rename",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                nameBox.Focus();
                return;
            }
        }
        DialogResult = DialogResult.OK;
        Close();
    }
}

internal sealed class ManagerForm : Form
{
    private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
    private static readonly Color SuccessColor = Color.FromArgb(21, 128, 61);
    private static readonly Color FailColor = Color.FromArgb(185, 28, 28);
    private static readonly Color WarnColor = Color.FromArgb(180, 83, 9);

    private static readonly Regex LsLinePattern = new Regex(
        @"^-\S+\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(\d{4}-\d{2}-\d{2})\s+(\d{2}:\d{2})\s+(.+)$");

    private readonly string host;
    private readonly string remoteDir;
    private readonly string adbExe;
    private string serial = "";

    private Label infoLabel;
    private ListView listView;
    private Label statusLabel;
    private Button refreshButton;
    private Button pullButton;
    private Button renameButton;
    private Button deleteButton;
    private Button closeButton;
    private bool busy;

    public ManagerForm(string host, string remoteDir, string adbExe)
    {
        this.host = host;
        this.remoteDir = remoteDir;
        this.adbExe = adbExe;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "SRT Manager";
        ClientSize = new Size(520, 388);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        BackColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9f);

        infoLabel = new Label();
        infoLabel.Location = new Point(12, 10);
        infoLabel.Size = new Size(496, 18);
        infoLabel.Text = "TV " + host + "  \u00b7  " + remoteDir;
        infoLabel.ForeColor = TextMuted;
        infoLabel.AutoEllipsis = true;

        listView = new ListView();
        listView.Location = new Point(12, 32);
        listView.Size = new Size(496, 278);
        listView.View = View.Details;
        listView.FullRowSelect = true;
        listView.HideSelection = false;
        listView.MultiSelect = false;
        listView.Sorting = SortOrder.Ascending;
        listView.Columns.Add("Name", 256);
        listView.Columns.Add("Size", 86);
        listView.Columns.Add("Modified", 130);
        listView.DoubleClick += FileList_DoubleClick;

        statusLabel = new Label();
        statusLabel.Location = new Point(12, 316);
        statusLabel.Size = new Size(496, 18);
        statusLabel.Text = "";
        statusLabel.ForeColor = TextMuted;
        statusLabel.AutoEllipsis = true;

        refreshButton = new Button();
        refreshButton.Text = "Refresh";
        refreshButton.Location = new Point(12, 346);
        refreshButton.Size = new Size(84, 28);
        refreshButton.Click += RefreshButton_Click;

        pullButton = new Button();
        pullButton.Text = "Pull\u2026";
        pullButton.Location = new Point(196, 346);
        pullButton.Size = new Size(70, 28);
        pullButton.Click += PullButton_Click;

        renameButton = new Button();
        renameButton.Text = "Rename\u2026";
        renameButton.Location = new Point(274, 346);
        renameButton.Size = new Size(88, 28);
        renameButton.Click += RenameButton_Click;

        deleteButton = new Button();
        deleteButton.Text = "Delete";
        deleteButton.Location = new Point(370, 346);
        deleteButton.Size = new Size(66, 28);
        deleteButton.Click += DeleteButton_Click;

        closeButton = new Button();
        closeButton.Text = "Close";
        closeButton.Location = new Point(444, 346);
        closeButton.Size = new Size(64, 28);
        closeButton.Click += CloseButton_Click;

        Controls.Add(infoLabel);
        Controls.Add(listView);
        Controls.Add(statusLabel);
        Controls.Add(refreshButton);
        Controls.Add(pullButton);
        Controls.Add(renameButton);
        Controls.Add(deleteButton);
        Controls.Add(closeButton);

        Shown += ManagerForm_Shown;
        KeyPreview = true;
        KeyDown += Form_KeyDown;
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (busy)
        {
            e.Cancel = true;
            SetStatus("Please wait \u2014 still working\u2026", WarnColor);
            return;
        }
        base.OnFormClosing(e);
    }

    private async void ManagerForm_Shown(object sender, EventArgs e)
    {
        await RefreshListAsync();
    }

    private void SetBusy(bool value)
    {
        busy = value;
        refreshButton.Enabled = !value;
        pullButton.Enabled = !value;
        renameButton.Enabled = !value;
        deleteButton.Enabled = !value;
        closeButton.Enabled = !value;
        listView.Enabled = !value;
    }

    private void SetStatus(string text, Color color)
    {
        statusLabel.Text = text;
        statusLabel.ForeColor = color;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024)
        {
            return bytes + " B";
        }
        double kb = bytes / 1024.0;
        if (kb < 1024)
        {
            return kb.ToString("0.#", CultureInfo.InvariantCulture) + " KB";
        }
        double mb = kb / 1024.0;
        if (mb < 1024)
        {
            return mb.ToString("0.#", CultureInfo.InvariantCulture) + " MB";
        }
        return (mb / 1024.0).ToString("0.##", CultureInfo.InvariantCulture) + " GB";
    }

    private string SelectedFileName()
    {
        if (listView.SelectedItems.Count == 0)
        {
            SetStatus("Select a file first.", WarnColor);
            return null;
        }
        return listView.SelectedItems[0].Tag as string;
    }

    private async Task RefreshListAsync()
    {
        SetBusy(true);
        SetStatus("Connecting to " + host + "\u2026", TextMuted);
        try
        {
            AdbResult connect = await AdbUtil.RunAsync(adbExe, "connect " + AdbUtil.Quote(host), 15000);
            string connectText = AdbUtil.Combined(connect);
            string connectedSerial = AdbUtil.ParseConnectedSerial(connectText);
            if (connectedSerial == null)
            {
                string detail = AdbUtil.OneLine(connectText);
                SetStatus("Connection failed" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
                return;
            }
            serial = connectedSerial;

            await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " shell " + AdbUtil.Quote("mkdir -p " + AdbUtil.ShellQuoteSingle(remoteDir)),
                15000);

            AdbResult ls = await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " shell " + AdbUtil.Quote("ls -l " + AdbUtil.ShellQuoteSingle(remoteDir)),
                30000);
            if (ls.ExitCode != 0 || AdbUtil.HasErrorText(ls.Error))
            {
                string detail = AdbUtil.OneLine(AdbUtil.Combined(ls));
                SetStatus("Could not read folder" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
                return;
            }

            listView.BeginUpdate();
            listView.Items.Clear();
            foreach (string rawLine in ls.Output.Split('\n'))
            {
                string line = rawLine.Trim();
                Match lineMatch = LsLinePattern.Match(line);
                if (!lineMatch.Success)
                {
                    continue;
                }
                string name = lineMatch.Groups[4].Value.Trim();
                if (name.Length == 0)
                {
                    continue;
                }
                long size;
                long.TryParse(lineMatch.Groups[1].Value, out size);

                ListViewItem item = new ListViewItem(name);
                item.SubItems.Add(FormatSize(size));
                item.SubItems.Add(lineMatch.Groups[2].Value + " " + lineMatch.Groups[3].Value);
                item.Tag = name;
                listView.Items.Add(item);
            }
            listView.EndUpdate();
            listView.Sort();

            int count = listView.Items.Count;
            if (count == 0)
            {
                SetStatus("Folder is empty.", TextMuted);
            }
            else
            {
                SetStatus(count + (count == 1 ? " file in folder." : " files in folder."), TextMuted);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Something went wrong: " + AdbUtil.OneLine(ex.Message), FailColor);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RefreshButton_Click(object sender, EventArgs e)
    {
        await RefreshListAsync();
    }

    private async void PullButton_Click(object sender, EventArgs e)
    {
        await PullSelectedAsync();
    }

    private async void FileList_DoubleClick(object sender, EventArgs e)
    {
        if (!busy && listView.SelectedItems.Count > 0)
        {
            await PullSelectedAsync();
        }
    }

    private async Task PullSelectedAsync()
    {
        string name = SelectedFileName();
        if (name == null)
        {
            return;
        }

        string destination;
        using (SaveFileDialog dialog = new SaveFileDialog())
        {
            dialog.Title = "Save to";
            dialog.FileName = AdbUtil.SanitizeFileName(name);
            dialog.OverwritePrompt = true;
            string downloads = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            if (Directory.Exists(downloads))
            {
                dialog.InitialDirectory = downloads;
            }
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            destination = dialog.FileName;
        }

        SetBusy(true);
        SetStatus("Pulling " + name + " \u2026", TextMuted);
        try
        {
            AdbResult r = await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " pull " + AdbUtil.Quote(remoteDir + "/" + name) + " " + AdbUtil.Quote(destination),
                600000);
            if (r.ExitCode == 0 && !AdbUtil.HasErrorText(r.Error))
            {
                SetStatus("Saved to " + destination, SuccessColor);
            }
            else
            {
                string detail = AdbUtil.OneLine(AdbUtil.Combined(r));
                SetStatus("Pull failed" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Something went wrong: " + AdbUtil.OneLine(ex.Message), FailColor);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void RenameButton_Click(object sender, EventArgs e)
    {
        string oldName = SelectedFileName();
        if (oldName == null)
        {
            return;
        }

        string newName;
        using (RenameForm dialog = new RenameForm(oldName))
        {
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            newName = dialog.NewName;
        }
        if (newName == oldName)
        {
            return;
        }

        SetBusy(true);
        SetStatus("Renaming " + oldName + " \u2026", TextMuted);
        try
        {
            AdbResult r = await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " shell " + AdbUtil.Quote(
                    "mv " + AdbUtil.ShellQuoteSingle(remoteDir + "/" + oldName) + " "
                         + AdbUtil.ShellQuoteSingle(remoteDir + "/" + newName)),
                30000);
            if (r.ExitCode == 0 && !AdbUtil.HasErrorText(AdbUtil.Combined(r)))
            {
                await RefreshListAsync();
                SetStatus("Renamed " + oldName + " \u2192 " + newName, SuccessColor);
            }
            else
            {
                string detail = AdbUtil.OneLine(AdbUtil.Combined(r));
                SetStatus("Rename failed" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Something went wrong: " + AdbUtil.OneLine(ex.Message), FailColor);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private async void DeleteButton_Click(object sender, EventArgs e)
    {
        string name = SelectedFileName();
        if (name == null)
        {
            return;
        }
        if (MessageBox.Show(this, "Delete \"" + name + "\" from the TV?", "SRT Manager",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes)
        {
            return;
        }

        SetBusy(true);
        SetStatus("Deleting " + name + " \u2026", TextMuted);
        try
        {
            AdbResult r = await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " shell " + AdbUtil.Quote(
                    "rm -f " + AdbUtil.ShellQuoteSingle(remoteDir + "/" + name)),
                30000);
            if (r.ExitCode == 0 && !AdbUtil.HasErrorText(AdbUtil.Combined(r)))
            {
                await RefreshListAsync();
                SetStatus("Deleted " + name, SuccessColor);
            }
            else
            {
                string detail = AdbUtil.OneLine(AdbUtil.Combined(r));
                SetStatus("Delete failed" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
            }
        }
        catch (Exception ex)
        {
            SetStatus("Something went wrong: " + AdbUtil.OneLine(ex.Message), FailColor);
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void CloseButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void Form_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
        }
    }
}

internal sealed class MainForm : Form
{
    private static readonly Color HighlightColor = Color.FromArgb(219, 234, 254);
    private static readonly Color TextMuted = Color.FromArgb(100, 116, 139);
    private static readonly Color TextBody = Color.FromArgb(51, 65, 85);
    private static readonly Color SuccessColor = Color.FromArgb(21, 128, 61);
    private static readonly Color FailColor = Color.FromArgb(185, 28, 28);
    private static readonly Color WarnColor = Color.FromArgb(180, 83, 9);

    private AppSettings settings;
    private string tvHost;
    private string remoteDir;
    private string adbPath;

    private Panel dropPanel;
    private Label dropTitle;
    private Label dropSub;
    private Label dropHint;
    private RichTextBox logBox;
    private Label statusLabel;
    private Button managerButton;
    private Button settingsButton;
    private Button closeButton;
    private bool busy;

    public MainForm()
    {
        settings = AppSettings.Load();
        tvHost = settings.TvHost;
        remoteDir = settings.RemoteDir;
        adbPath = settings.AdbPath;

        AutoScaleDimensions = new SizeF(96f, 96f);
        AutoScaleMode = AutoScaleMode.Dpi;

        Text = "Subtitle Pusher";
        ClientSize = new Size(560, 352);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Color.FromArgb(241, 245, 249);
        Font = new Font("Segoe UI", 9f);

        dropPanel = new Panel();
        dropPanel.Location = new Point(12, 12);
        dropPanel.Size = new Size(536, 148);
        dropPanel.BackColor = Color.White;
        dropPanel.Paint += DropPanel_Paint;

        dropTitle = new Label();
        dropTitle.Location = new Point(10, 32);
        dropTitle.Size = new Size(516, 34);
        dropTitle.Text = "Drop subtitle files here";
        dropTitle.Font = new Font("Segoe UI", 13.5f, FontStyle.Bold);
        dropTitle.ForeColor = Color.FromArgb(15, 23, 42);
        dropTitle.BackColor = Color.White;
        dropTitle.TextAlign = ContentAlignment.MiddleCenter;

        dropSub = new Label();
        dropSub.Location = new Point(10, 72);
        dropSub.Size = new Size(516, 22);
        dropSub.Font = new Font("Segoe UI", 8.5f);
        dropSub.ForeColor = TextMuted;
        dropSub.BackColor = Color.White;
        dropSub.TextAlign = ContentAlignment.MiddleCenter;
        dropSub.AutoEllipsis = true;

        dropHint = new Label();
        dropHint.Location = new Point(10, 102);
        dropHint.Size = new Size(516, 18);
        dropHint.Text = "Drop any files, or click here to pick them (.zip sends .srt only)";
        dropHint.Font = new Font("Segoe UI", 8f);
        dropHint.ForeColor = Color.FromArgb(148, 163, 184);
        dropHint.BackColor = Color.White;
        dropHint.TextAlign = ContentAlignment.MiddleCenter;

        dropPanel.Controls.Add(dropTitle);
        dropPanel.Controls.Add(dropSub);
        dropPanel.Controls.Add(dropHint);

        logBox = new RichTextBox();
        logBox.Location = new Point(12, 172);
        logBox.Size = new Size(536, 122);
        logBox.ReadOnly = true;
        logBox.BackColor = Color.White;
        logBox.BorderStyle = BorderStyle.FixedSingle;
        logBox.DetectUrls = false;
        logBox.Font = new Font("Segoe UI", 9f);
        logBox.ScrollBars = RichTextBoxScrollBars.Vertical;
        logBox.TabStop = false;

        statusLabel = new Label();
        statusLabel.Location = new Point(12, 304);
        statusLabel.Size = new Size(252, 34);
        statusLabel.Text = "Ready.";
        statusLabel.ForeColor = TextBody;
        statusLabel.TextAlign = ContentAlignment.MiddleLeft;
        statusLabel.AutoEllipsis = true;

        managerButton = new Button();
        managerButton.Text = "SRT Manager";
        managerButton.Location = new Point(274, 306);
        managerButton.Size = new Size(100, 30);
        managerButton.Click += ManagerButton_Click;

        settingsButton = new Button();
        settingsButton.Text = "Settings";
        settingsButton.Location = new Point(382, 306);
        settingsButton.Size = new Size(76, 30);
        settingsButton.Click += SettingsButton_Click;

        closeButton = new Button();
        closeButton.Text = "Close";
        closeButton.Location = new Point(466, 306);
        closeButton.Size = new Size(82, 30);
        closeButton.Click += CloseButton_Click;

        Controls.Add(dropPanel);
        Controls.Add(logBox);
        Controls.Add(statusLabel);
        Controls.Add(managerButton);
        Controls.Add(settingsButton);
        Controls.Add(closeButton);

        UpdateInfoText();

        WireDrop(this);
        WireDrop(dropPanel);
        WireDrop(dropTitle);
        WireDrop(dropSub);
        WireDrop(dropHint);
        WireDrop(logBox);
        WireDrop(statusLabel);

        dropPanel.Cursor = Cursors.Hand;
        dropTitle.Cursor = Cursors.Hand;
        dropSub.Cursor = Cursors.Hand;
        dropHint.Cursor = Cursors.Hand;
        dropPanel.Click += PickFiles_Click;
        dropTitle.Click += PickFiles_Click;
        dropSub.Click += PickFiles_Click;
        dropHint.Click += PickFiles_Click;

        KeyPreview = true;
        KeyDown += Form_KeyDown;
    }

    private void UpdateInfoText()
    {
        dropSub.Text = "Android TV " + tvHost + "  \u2192  " + remoteDir;
    }

    private void WireDrop(Control control)
    {
        control.AllowDrop = true;
        control.DragEnter += OnDragEnter;
        control.DragLeave += OnDragLeave;
        control.DragDrop += OnDragDrop;
    }

    private void DropPanel_Paint(object sender, PaintEventArgs e)
    {
        using (Pen pen = new Pen(Color.FromArgb(148, 163, 184), 1.5f))
        {
            pen.DashStyle = DashStyle.Dash;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.DrawRectangle(pen, 5, 5, dropPanel.Width - 11, dropPanel.Height - 11);
        }
    }

    private void SetDropHighlight(bool on)
    {
        Color bg = on ? HighlightColor : Color.White;
        dropPanel.BackColor = bg;
        dropTitle.BackColor = bg;
        dropSub.BackColor = bg;
        dropHint.BackColor = bg;
    }

    private void OnDragEnter(object sender, DragEventArgs e)
    {
        if (!busy && e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effect = DragDropEffects.Copy;
            SetDropHighlight(true);
        }
        else
        {
            e.Effect = DragDropEffects.None;
        }
    }

    private void OnDragLeave(object sender, EventArgs e)
    {
        SetDropHighlight(false);
    }

    private async void PickFiles_Click(object sender, EventArgs e)
    {
        if (busy)
        {
            SetStatus("Still sending \u2014 please wait.", WarnColor);
            return;
        }
        string[] files;
        using (OpenFileDialog dialog = new OpenFileDialog())
        {
            dialog.Title = "Pick subtitle files";
            dialog.Multiselect = true;
            dialog.Filter = "Subtitles and zips|*.srt;*.ass;*.ssa;*.sub;*.idx;*.sup;*.vtt;*.smi;*.zip|Zip archives (*.zip)|*.zip|All files (*.*)|*.*";
            if (dialog.ShowDialog(this) != DialogResult.OK)
            {
                return;
            }
            files = dialog.FileNames;
        }
        await SendFilesAsync(files);
    }

    private async void OnDragDrop(object sender, DragEventArgs e)
    {
        SetDropHighlight(false);
        if (busy)
        {
            SetStatus("Still sending the previous files \u2014 please wait.", WarnColor);
            return;
        }
        string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
        if (files == null || files.Length == 0)
        {
            return;
        }
        await SendFilesAsync(files);
    }

    private async Task SendFilesAsync(string[] files)
    {
        busy = true;
        string host = tvHost;
        string dir = remoteDir;
        string adbExe = adbPath.Length > 0 ? adbPath : "adb";
        string batchDir = Path.Combine(Path.GetTempPath(), "SubtitlePusher", Guid.NewGuid().ToString("N"));

        try
        {
            Directory.CreateDirectory(batchDir);

            List<PushItem> items = new List<PushItem>();
            int failed = 0;

            foreach (string source in files)
            {
                string name = Path.GetFileName(source);

                if (Directory.Exists(source))
                {
                    AppendLog("Skipped folder: " + name, WarnColor);
                    continue;
                }
                if (!File.Exists(source))
                {
                    failed++;
                    AppendLog("Failed " + name + " \u2014 file not found", FailColor);
                    continue;
                }

                if (IsZipFile(source))
                {
                    try
                    {
                        int before = items.Count;
                        ExtractZipSubtitles(source, batchDir, items);
                        int added = items.Count - before;
                        if (added > 0)
                        {
                            AppendLog("Unpacked " + added + (added == 1 ? " subtitle" : " subtitles") + " from " + name, TextMuted);
                        }
                        else
                        {
                            failed++;
                            AppendLog("Failed " + name + " \u2014 no .srt files inside", FailColor);
                        }
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        AppendLog("Failed " + name + " \u2014 " + AdbUtil.OneLine(ex.Message), FailColor);
                    }
                    continue;
                }

                try
                {
                    string staged = StageCopy(source, batchDir);
                    items.Add(new PushItem { LocalPath = staged, DisplayName = Path.GetFileName(staged) });
                }
                catch (Exception ex)
                {
                    failed++;
                    AppendLog("Failed " + name + " \u2014 " + AdbUtil.OneLine(ex.Message), FailColor);
                }
            }

            if (items.Count == 0)
            {
                if (failed > 0)
                {
                    SetStatus("Nothing sent \u2014 " + failed + " failed.", FailColor);
                }
                else
                {
                    SetStatus("Nothing was sent.", WarnColor);
                }
                return;
            }

            SetStatus("Connecting to " + host + "\u2026", TextBody);
            AppendLog("Connecting to " + host + " \u2026", TextMuted);

            AdbResult connect = await AdbUtil.RunAsync(adbExe, "connect " + AdbUtil.Quote(host), 15000);
            string connectText = AdbUtil.Combined(connect);
            string serial = AdbUtil.ParseConnectedSerial(connectText);
            if (serial == null)
            {
                string detail = AdbUtil.OneLine(connectText);
                AppendLog("Connection failed" + (detail.Length > 0 ? ": " + detail : ""), FailColor);
                SetStatus("Connection failed.", FailColor);
                return;
            }

            AppendLog("Connected to " + serial, SuccessColor);
            SetStatus("Connected. Sending\u2026", TextBody);

            await AdbUtil.RunAsync(adbExe,
                "-s " + AdbUtil.Quote(serial) + " shell " + AdbUtil.Quote("mkdir -p " + AdbUtil.ShellQuoteSingle(dir)),
                15000);

            int sent = 0;
            foreach (PushItem item in items)
            {
                SetStatus("Sending " + item.DisplayName + " \u2026", TextBody);
                AdbResult push = await AdbUtil.RunAsync(adbExe,
                    "-s " + AdbUtil.Quote(serial) + " push " + AdbUtil.Quote(item.LocalPath) + " " + AdbUtil.Quote(dir + "/"),
                    600000);

                bool ok = push.ExitCode == 0 && !AdbUtil.HasErrorText(push.Error);
                if (ok)
                {
                    sent++;
                    AppendLog("Sent " + item.DisplayName, SuccessColor);
                }
                else
                {
                    failed++;
                    string detail = AdbUtil.OneLine(AdbUtil.Combined(push));
                    AppendLog("Failed " + item.DisplayName + (detail.Length > 0 ? " \u2014 " + detail : ""), FailColor);
                }
            }

            if (failed == 0 && sent > 0)
            {
                SetStatus("Done \u2014 " + sent + (sent == 1 ? " file sent." : " files sent."), SuccessColor);
            }
            else if (failed > 0)
            {
                SetStatus("Finished \u2014 " + sent + " sent, " + failed + " failed.", FailColor);
            }
            else
            {
                SetStatus("Nothing was sent.", WarnColor);
            }
        }
        catch (Exception ex)
        {
            AppendLog("Unexpected error: " + ex.Message, FailColor);
            SetStatus("Something went wrong.", FailColor);
        }
        finally
        {
            try { Directory.Delete(batchDir, true); } catch { }
            busy = false;
        }
    }

    private static bool IsZipFile(string path)
    {
        return string.Equals(Path.GetExtension(path), ".zip", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsSrtName(string fileName)
    {
        return string.Equals(Path.GetExtension(fileName), ".srt", StringComparison.OrdinalIgnoreCase);
    }

    private static void ExtractZipSubtitles(string zipPath, string batchDir, List<PushItem> items)
    {
        using (ZipArchive archive = ZipFile.OpenRead(zipPath))
        {
            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                string entryName = entry.FullName.Replace('\\', '/');
                if (entryName.EndsWith("/"))
                {
                    continue;
                }
                if (entryName.StartsWith("__MACOSX/", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string name = Path.GetFileName(entryName);
                if (name.StartsWith("._"))
                {
                    continue;
                }
                if (!IsSrtName(name))
                {
                    continue;
                }

                string folderHint = "";
                int slash = entryName.LastIndexOf('/');
                if (slash > 0)
                {
                    string parent = entryName.Substring(0, slash);
                    int earlier = parent.LastIndexOf('/');
                    if (earlier >= 0)
                    {
                        parent = parent.Substring(earlier + 1);
                    }
                    folderHint = AdbUtil.SanitizeFileName(parent);
                }

                string target = UniquePath(Path.Combine(batchDir, AdbUtil.SanitizeFileName(name)), folderHint);
                using (Stream input = entry.Open())
                using (FileStream output = File.Create(target))
                {
                    input.CopyTo(output);
                }
                items.Add(new PushItem { LocalPath = target, DisplayName = Path.GetFileName(target) });
            }
        }
    }

    private static string StageCopy(string sourcePath, string batchDir)
    {
        string name = AdbUtil.SanitizeFileName(Path.GetFileName(sourcePath));
        string target = UniquePath(Path.Combine(batchDir, name), "");
        File.Copy(sourcePath, target, false);
        return target;
    }

    private static string UniquePath(string desiredPath, string folderHint)
    {
        if (!File.Exists(desiredPath))
        {
            return desiredPath;
        }

        string directory = Path.GetDirectoryName(desiredPath);
        string baseName = Path.GetFileNameWithoutExtension(desiredPath);
        string extension = Path.GetExtension(desiredPath);

        if (!string.IsNullOrEmpty(folderHint))
        {
            string alternate = Path.Combine(directory, folderHint + " - " + baseName + extension);
            if (!File.Exists(alternate))
            {
                return alternate;
            }
        }

        for (int n = 2; ; n++)
        {
            string alternate = Path.Combine(directory, baseName + " (" + n + ")" + extension);
            if (!File.Exists(alternate))
            {
                return alternate;
            }
        }
    }

    private void AppendLog(string text, Color color)
    {
        logBox.SelectionStart = logBox.TextLength;
        logBox.SelectionLength = 0;
        logBox.SelectionColor = color;
        logBox.AppendText(text + Environment.NewLine);
        logBox.SelectionStart = logBox.TextLength;
        logBox.ScrollToCaret();
    }

    private void SetStatus(string text, Color color)
    {
        statusLabel.Text = text;
        statusLabel.ForeColor = color;
    }

    private void ManagerButton_Click(object sender, EventArgs e)
    {
        if (busy)
        {
            SetStatus("Still sending \u2014 please wait.", WarnColor);
            return;
        }
        string adbExe = adbPath.Length > 0 ? adbPath : "adb";
        using (ManagerForm manager = new ManagerForm(tvHost, remoteDir, adbExe))
        {
            manager.ShowDialog(this);
        }
    }

    private void SettingsButton_Click(object sender, EventArgs e)
    {
        if (busy)
        {
            SetStatus("Still sending \u2014 please wait.", WarnColor);
            return;
        }
        using (SettingsForm dialog = new SettingsForm(tvHost, remoteDir, adbPath))
        {
            if (dialog.ShowDialog(this) == DialogResult.OK)
            {
                tvHost = dialog.ResultTvHost;
                remoteDir = dialog.ResultRemoteDir;
                adbPath = dialog.ResultAdbPath;
                settings.TvHost = tvHost;
                settings.RemoteDir = remoteDir;
                settings.AdbPath = adbPath;
                settings.Save();
                UpdateInfoText();
                SetStatus("Settings saved.", SuccessColor);
            }
        }
    }

    private void CloseButton_Click(object sender, EventArgs e)
    {
        Close();
    }

    private void Form_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape)
        {
            Close();
        }
    }
}
