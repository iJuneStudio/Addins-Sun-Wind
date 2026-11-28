using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Windows.Forms;
using System.Xml;

[assembly: AssemblyTitle("Sun & Wind Study Setup for Revit 2025")]
[assembly: AssemblyProduct("Sun & Wind Study")]
[assembly: AssemblyVersion("1.3.3.0")]
[assembly: AssemblyFileVersion("1.3.3.0")]

internal static class Setup
{
    private const string Product = "Sun & Wind Study";

    [STAThread]
    private static void Main()
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SetupWindow());
    }

    internal static bool IsRevit2025(string path)
    {
        var api = Path.Combine(path, "RevitAPI.dll");
        return File.Exists(api) && FileVersionInfo.GetVersionInfo(api).FileMajorPart == 25 &&
            File.Exists(Path.Combine(path, "Revit.exe"));
    }

    private static bool RevitIsOpen()
    {
        var processes = Process.GetProcessesByName("Revit");
        foreach (var process in processes) process.Dispose();
        return processes.Length != 0;
    }

    private sealed class SetupWindow : Form
    {
        private readonly TextBox revitPath = new TextBox();

        internal SetupWindow()
        {
            Text = Product + " Setup";
            Font = new Font("Segoe UI", 10);
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(550, 287);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            BackColor = Color.FromArgb(247, 250, 255);

            Controls.Add(new Label
            {
                Text = Product, Location = new Point(23, 18), AutoSize = true,
                Font = new Font(Font.FontFamily, 21, FontStyle.Bold),
                ForeColor = Color.FromArgb(28, 62, 113)
            });
            Controls.Add(new Label
            {
                Text = "Autodesk Revit 2025   ·   เวอร์ชัน 1.3.3   ·   จำลองประตูและหน้าต่างเปิด",
                Location = new Point(26, 64), Size = new Size(504, 28)
            });
            Controls.Add(new Label
            {
                Text = "ติดตั้งสำหรับผู้ใช้ปัจจุบัน กรุณาปิด Revit ก่อนติดตั้งหรือถอนการติดตั้ง",
                Location = new Point(26, 101), Size = new Size(504, 31)
            });
            Controls.Add(new Label
            {
                Text = "โฟลเดอร์ติดตั้ง Revit 2025", Location = new Point(26, 143), AutoSize = true
            });
            revitPath.SetBounds(26, 171, 395, 30);
            revitPath.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Autodesk", "Revit 2025");
            Controls.Add(revitPath);
            AddButton("เลือก…", 429, 169, 95, ChooseFolder);
            var install = AddButton("ติดตั้ง / อัปเดต", 26, 225, 150, () => RunChange(true));
            AcceptButton = install;
            AddButton("ถอนการติดตั้ง", 185, 225, 145, () => RunChange(false));
            var close = AddButton("ปิด", 429, 225, 95, Close);
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
        }

        private Button AddButton(string text, int x, int y, int width, Action action)
        {
            var button = new Button { Text = text };
            button.SetBounds(x, y, width, 35);
            button.Click += (sender, args) => action();
            Controls.Add(button);
            return button;
        }

        private void ChooseFolder()
        {
            using (var picker = new FolderBrowserDialog())
            {
                picker.Description = "เลือกโฟลเดอร์ที่มี Revit.exe และ RevitAPI.dll ของ Revit 2025";
                picker.ShowNewFolderButton = false;
                if (Directory.Exists(revitPath.Text)) picker.SelectedPath = revitPath.Text;
                if (picker.ShowDialog(this) == DialogResult.OK) revitPath.Text = picker.SelectedPath;
            }
        }

        private void RunChange(bool install)
        {
            try
            {
                if (RevitIsOpen())
                {
                    MessageBox.Show(this, "ปิด Revit ทุกหน้าต่าง แล้วลองอีกครั้ง", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                var data = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
                var root = Path.Combine(data, "Autodesk", "Revit", "Addins", "2025");
                if (install)
                {
                    if (!IsRevit2025(revitPath.Text.Trim()))
                    {
                        MessageBox.Show(this, "กรุณาเลือกโฟลเดอร์ของ Autodesk Revit 2025", Text,
                            MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    Install(root);
                    MessageBox.Show(this, "ติดตั้งแล้ว เปิด Revit 2025 และไปที่แท็บ Sun & Wind Study", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    if (MessageBox.Show(this, "ถอน Sun & Wind Study ของผู้ใช้ปัจจุบันหรือไม่",
                        Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                        MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    Remove(root);
                    MessageBox.Show(this, "ถอนการติดตั้งแล้ว", Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
            }
            catch (Exception error)
            {
                MessageBox.Show(this, "ดำเนินการไม่สำเร็จ" + Environment.NewLine + error.Message,
                    Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }
    }

    internal static void Install(string root)
    {
        var folder = Path.Combine(root, "SunWindStudy");
        var assembly = Path.Combine(folder, "SunWindStudy.dll");
        var manifest = Path.Combine(root, "SunWindStudy.addin");
        Directory.CreateDirectory(folder);

        var xml = new XmlDocument { XmlResolver = null };
        using (var input = Payload("SunWindStudy.addin")) xml.Load(input);
        foreach (XmlNode node in xml.SelectNodes("/RevitAddIns/AddIn/Assembly")) node.InnerText = assembly;

        var token = "." + Guid.NewGuid().ToString("N") + ".tmp";
        var nextDll = assembly + token;
        var nextManifest = manifest + token;
        var priorDll = nextDll + ".bak";
        try
        {
            using (var input = Payload("SunWindStudy.dll"))
            using (var output = File.Create(nextDll)) input.CopyTo(output);
            xml.Save(nextManifest);

            bool upgrade = File.Exists(assembly);
            Commit(nextDll, assembly, upgrade ? priorDll : null);
            try
            {
                Commit(nextManifest, manifest, null);
            }
            catch
            {
                if (upgrade) Commit(priorDll, assembly, null);
                else File.Delete(assembly);
                throw;
            }
            DeleteStage(priorDll);
        }
        finally
        {
            DeleteStage(nextDll);
            DeleteStage(nextManifest);
        }
    }

    internal static void Remove(string root)
    {
        var folder = Path.Combine(root, "SunWindStudy");
        var assembly = Path.Combine(folder, "SunWindStudy.dll");
        var manifest = Path.Combine(root, "SunWindStudy.addin");
        var prior = manifest + "." + Guid.NewGuid().ToString("N") + ".tmp";
        bool hasManifest = File.Exists(manifest);
        if (hasManifest) File.Move(manifest, prior);
        try { File.Delete(assembly); }
        catch (DirectoryNotFoundException) { }
        catch
        {
            if (hasManifest) File.Move(prior, manifest);
            throw;
        }
        if (hasManifest) DeleteStage(prior);
        if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0)
            Directory.Delete(folder);
    }

    private static Stream Payload(string name)
    {
        var resource = typeof(Setup).Assembly.GetManifestResourceStream(name);
        if (resource == null) throw new InvalidDataException("Missing installer payload " + name);
        return resource;
    }

    private static void Commit(string staged, string target, string backup)
    {
        if (File.Exists(target)) File.Replace(staged, target, backup);
        else File.Move(staged, target);
    }

    private static void DeleteStage(string path)
    {
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}


