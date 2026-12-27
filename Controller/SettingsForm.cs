using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace FusionGateController
{
    public class SettingsForm : Form
    {
        private TextBox txtGameExe, txtGameDir, txtCrysisProcess;
        private TextBox txtPvzDir, txtPvzExe, txtPvzProcess;
        private TextBox txtOtherExe, txtOtherProcess;
        private CheckBox chkUseOther;
        private ComboBox cmbResolution;
        private TextBox txtResW, txtResH;
        private Label lblStatus;

        private string _configPath;

        public SettingsForm()
        {
            _configPath = Program.ConfigPath;
            Text = "FusionGate - Настройки";
            Size = new Size(760, 620);
            StartPosition = FormStartPosition.CenterScreen;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;

            int y = 12;
            int lw = 150, bw = 440;

            AddLabel("Игра (слежение за смертью):", 12, y); y += 20;
            txtGameExe = AddPathRow("Exe:", 12, y, lw, bw, ref y);
            txtGameDir = AddPathRow("Папка:", 12, y, lw, bw, ref y);
            AddLabel("Имя процесса игры (без .exe):", 12, y); y += 20;
            txtCrysisProcess = AddTextRow("", 12, y, lw, bw, ref y);
            y += 6;

            AddLabel("PvZ Fusion (запускается после смерти):", 12, y); y += 20;
            txtPvzDir = AddPathRow("Папка:", 12, y, lw, bw, ref y);
            txtPvzExe = AddTextRow("Exe имя:", 12, y, lw, bw, ref y);
            txtPvzProcess = AddTextRow("Процесс:", 12, y, lw, bw, ref y);
            y += 6;

            AddLabel("Другая игра (опционально):", 12, y); y += 20;
            chkUseOther = new CheckBox { Text = "Использовать «другую игру» вместо основной", Location = new Point(12, y), Width = 420 };
            Controls.Add(chkUseOther); y += 24;
            txtOtherExe = AddPathRow("Exe:", 12, y, lw, bw, ref y);
            txtOtherProcess = AddTextRow("Процесс:", 12, y, lw, bw, ref y);
            y += 6;

            AddLabel("Разрешение экрана:", 12, y); y += 20;
            cmbResolution = new ComboBox { Location = new Point(12, y), Width = 200, DropDownStyle = ComboBoxStyle.DropDownList };
            cmbResolution.Items.AddRange(new object[] { "1920x1080", "2560x1440", "3840x2160", "Текущее", "Вручную" });
            Controls.Add(cmbResolution);
            txtResW = new TextBox { Location = new Point(222, y), Width = 60 };
            txtResH = new TextBox { Location = new Point(292, y), Width = 60 };
            Controls.Add(txtResW); Controls.Add(txtResH);
            Controls.Add(new Label { Text = "x", Location = new Point(285, y + 3), Width = 10 });
            y += 30;
            cmbResolution.SelectedIndexChanged += (s, e) => UpdateResFields();

            var btnSave = new Button { Text = "Сохранить", Location = new Point(12, y), Width = 120, Height = 30 };
            var btnLaunch = new Button { Text = "Запустить игру", Location = new Point(142, y), Width = 130, Height = 30 };
            var btnCheck = new Button { Text = "Проверить путь", Location = new Point(282, y), Width = 130, Height = 30 };
            var btnReset = new Button { Text = "Сбросить к Crysis 2 + PvZ", Location = new Point(422, y), Width = 190, Height = 30 };
            Controls.Add(btnSave); Controls.Add(btnLaunch); Controls.Add(btnCheck); Controls.Add(btnReset);
            y += 38;

            lblStatus = new Label { Location = new Point(12, y), Width = 720, Height = 50, ForeColor = Color.DarkRed };
            Controls.Add(lblStatus);

            btnSave.Click += (s, e) => Save();
            btnLaunch.Click += (s, e) => LaunchGame();
            btnCheck.Click += (s, e) => CheckPaths();
            btnReset.Click += (s, e) => ResetDefaults();

            LoadValues();
            UpdateResFields();
        }

        private void AddLabel(string text, int x, int y)
        {
            Controls.Add(new Label { Text = text, Location = new Point(x, y), Width = 720, Font = new Font("Segoe UI", 9, FontStyle.Bold) });
        }

        private TextBox AddPathRow(string label, int x, int y, int lw, int bw, ref int ny)
        {
            Controls.Add(new Label { Text = label, Location = new Point(x, y + 3), Width = lw });
            var tb = new TextBox { Location = new Point(x + lw, y), Width = bw };
            Controls.Add(tb);
            var btn = new Button { Text = "...", Location = new Point(x + lw + bw + 5, y), Width = 30, Height = 23 };
            btn.Click += (s, e) =>
            {
                using var ofd = new OpenFileDialog();
                ofd.Filter = "Исполняемые файлы (*.exe)|*.exe|Все файлы (*.*)|*.*";
                if (ofd.ShowDialog() == DialogResult.OK) tb.Text = ofd.FileName;
            };
            Controls.Add(btn);
            var btnDir = new Button { Text = "📁", Location = new Point(x + lw + bw + 40, y), Width = 30, Height = 23 };
            btnDir.Click += (s, e) =>
            {
                using var fbd = new FolderBrowserDialog();
                if (fbd.ShowDialog() == DialogResult.OK) tb.Text = fbd.SelectedPath;
            };
            Controls.Add(btnDir);
            ny = y + 26;
            return tb;
        }

        private TextBox AddTextRow(string label, int x, int y, int lw, int bw, ref int ny)
        {
            Controls.Add(new Label { Text = label, Location = new Point(x, y + 3), Width = lw });
            var tb = new TextBox { Location = new Point(x + lw, y), Width = bw };
            Controls.Add(tb);
            ny = y + 26;
            return tb;
        }

        private Dictionary<string, string> ReadConfig()
        {
            var cfg = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(_configPath))
                {
                    foreach (string raw in File.ReadAllLines(_configPath))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) continue;
                        int eq = line.IndexOf('=');
                        if (eq <= 0) continue;
                        cfg[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }
            }
            catch { }
            return cfg;
        }

        private string Get(Dictionary<string, string> cfg, string key, string fallback)
        {
            return cfg.TryGetValue(key, out string v) && !string.IsNullOrWhiteSpace(v) ? v : fallback;
        }

        private void LoadValues()
        {
            var cfg = ReadConfig();
            txtGameExe.Text = Get(cfg, "GameExe", Program.GameExe);
            txtGameDir.Text = Get(cfg, "GameDir", Program.GameDir);
            txtCrysisProcess.Text = Get(cfg, "CrysisProcess", Program.CrysisName);
            txtPvzDir.Text = Get(cfg, "PvzDir", Program.PvzDir);
            txtPvzExe.Text = Get(cfg, "PvzExe", "PlantsVsZombiesRH.exe");
            txtPvzProcess.Text = Get(cfg, "PvzProcess", Program.PvzName);
            txtOtherExe.Text = Get(cfg, "OtherGameExe", Program.OtherGameExe);
            txtOtherProcess.Text = Get(cfg, "OtherGameProcess", Program.OtherGameProcess);
            string useOther = Get(cfg, "UseOtherGame", Program.UseOtherGame ? "true" : "false");
            chkUseOther.Checked = useOther.Equals("true", StringComparison.OrdinalIgnoreCase) || useOther == "1";

            string res = Get(cfg, "Resolution", Program.ResolutionW + "x" + Program.ResolutionH);
            int idx = cmbResolution.Items.IndexOf(res);
            if (idx >= 0) cmbResolution.SelectedIndex = idx;
            else cmbResolution.SelectedIndex = 4;
            var rp = res.Split('x');
            if (rp.Length == 2) { txtResW.Text = rp[0]; txtResH.Text = rp[1]; }
            else { txtResW.Text = Program.ResolutionW.ToString(); txtResH.Text = Program.ResolutionH.ToString(); }
        }

        private void UpdateResFields()
        {
            string sel = cmbResolution.SelectedItem?.ToString() ?? "";
            bool manual = sel == "Вручную";
            txtResW.Enabled = manual;
            txtResH.Enabled = manual;
            if (!manual && sel != "Текущее" && sel.Contains("x"))
            {
                var parts = sel.Split('x');
                if (parts.Length == 2) { txtResW.Text = parts[0]; txtResH.Text = parts[1]; }
            }
            else if (sel == "Текущее")
            {
                var b = Screen.PrimaryScreen.Bounds;
                txtResW.Text = b.Width.ToString();
                txtResH.Text = b.Height.ToString();
            }
        }

        private (int w, int h) GetResolution()
        {
            string sel = cmbResolution.SelectedItem?.ToString() ?? "";
            if (sel == "Текущее")
            {
                var b = Screen.PrimaryScreen.Bounds;
                return (b.Width, b.Height);
            }
            if (sel != "Вручную" && sel.Contains("x"))
            {
                var parts = sel.Split('x');
                if (parts.Length == 2 && int.TryParse(parts[0], out int w) && int.TryParse(parts[1], out int h))
                    return (w, h);
            }
            if (int.TryParse(txtResW.Text, out int mw) && int.TryParse(txtResH.Text, out int mh))
                return (mw, mh);
            return (Program.ResolutionW, Program.ResolutionH);
        }

        private void Save()
        {
            try
            {
                var lines = new List<string>();
                // Read existing to preserve other keys
                var existing = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(_configPath))
                {
                    foreach (string raw in File.ReadAllLines(_configPath))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#") || line.StartsWith(";")) { lines.Add(raw); continue; }
                        int eq = line.IndexOf('=');
                        if (eq <= 0) { lines.Add(raw); continue; }
                        existing[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
                }

                // Update values
                SetKey(existing, lines, "GameExe", txtGameExe.Text.Trim());
                SetKey(existing, lines, "GameDir", txtGameDir.Text.Trim());
                SetKey(existing, lines, "CrysisProcess", txtCrysisProcess.Text.Trim());
                SetKey(existing, lines, "PvzDir", txtPvzDir.Text.Trim());
                SetKey(existing, lines, "PvzExe", txtPvzExe.Text.Trim());
                SetKey(existing, lines, "PvzProcess", txtPvzProcess.Text.Trim());
                SetKey(existing, lines, "OtherGameExe", txtOtherExe.Text.Trim());
                SetKey(existing, lines, "OtherGameProcess", txtOtherProcess.Text.Trim());
                SetKey(existing, lines, "UseOtherGame", chkUseOther.Checked ? "true" : "false");
                var (w, h) = GetResolution();
                SetKey(existing, lines, "Resolution", w + "x" + h);

                File.WriteAllLines(_configPath, lines, Encoding.UTF8);

                // Reload Program state
                Program.CrysisName = txtCrysisProcess.Text.Trim();
                if (chkUseOther.Checked && !string.IsNullOrWhiteSpace(txtOtherProcess.Text))
                    Program.CrysisName = txtOtherProcess.Text.Trim();
                Program.PvzDir = txtPvzDir.Text.Trim();
                Program.PvzExe = Path.Combine(Program.PvzDir, txtPvzExe.Text.Trim());
                Program.PvzName = txtPvzProcess.Text.Trim();
                Program.GameExe = txtGameExe.Text.Trim();
                Program.GameDir = txtGameDir.Text.Trim();
                Program.OtherGameExe = txtOtherExe.Text.Trim();
                Program.OtherGameProcess = txtOtherProcess.Text.Trim();
                Program.UseOtherGame = chkUseOther.Checked;
                Program.ResolutionW = w;
                Program.ResolutionH = h;

                lblStatus.ForeColor = Color.DarkGreen;
                lblStatus.Text = "Сохранено: " + _configPath;
            }
            catch (Exception ex)
            {
                lblStatus.ForeColor = Color.DarkRed;
                lblStatus.Text = "Ошибка сохранения: " + ex.Message;
            }
        }

        private void SetKey(Dictionary<string, string> existing, List<string> lines, string key, string value)
        {
            existing[key] = value;
            bool found = false;
            for (int i = 0; i < lines.Count; i++)
            {
                string l = lines[i].Trim();
                if (l.Length == 0 || l.StartsWith("#") || l.StartsWith(";")) continue;
                int eq = l.IndexOf('=');
                if (eq <= 0) continue;
                if (string.Equals(l.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                {
                    lines[i] = key + "=" + value;
                    found = true;
                    break;
                }
            }
            if (!found) lines.Add(key + "=" + value);
        }

        private void LaunchGame()
        {
            string exe = chkUseOther.Checked && !string.IsNullOrWhiteSpace(txtOtherExe.Text)
                ? txtOtherExe.Text.Trim() : txtGameExe.Text.Trim();
            if (string.IsNullOrWhiteSpace(exe) || !File.Exists(exe))
            {
                lblStatus.ForeColor = Color.DarkRed;
                lblStatus.Text = "Файл игры не найден: " + exe;
                return;
            }
            try
            {
                Process.Start(new ProcessStartInfo { FileName = exe, UseShellExecute = true });
                lblStatus.ForeColor = Color.DarkGreen;
                lblStatus.Text = "Запущено: " + exe;
            }
            catch (Exception ex)
            {
                lblStatus.ForeColor = Color.DarkRed;
                lblStatus.Text = "Не удалось запустить: " + ex.Message;
            }
        }

        private void CheckPaths()
        {
            var sb = new StringBuilder();
            Check(sb, "Game exe", txtGameExe.Text.Trim());
            Check(sb, "Game dir", txtGameDir.Text.Trim());
            Check(sb, "PvZ dir", txtPvzDir.Text.Trim());
            if (chkUseOther.Checked) Check(sb, "Other game exe", txtOtherExe.Text.Trim());
            string pvzExePath = Path.Combine(txtPvzDir.Text.Trim(), txtPvzExe.Text.Trim());
            Check(sb, "PvZ exe", pvzExePath);
            lblStatus.ForeColor = !sb.ToString().Contains("ОШИБКА") && !sb.ToString().Contains("пусто") ? Color.DarkGreen : Color.DarkRed;
            lblStatus.Text = sb.ToString();
        }

        private void Check(StringBuilder sb, string name, string path)
        {
            if (string.IsNullOrWhiteSpace(path)) { sb.Append(name + ": пусто. "); return; }
            if (File.Exists(path) || Directory.Exists(path)) sb.Append(name + ": ОК. ");
            else sb.Append(name + ": ОШИБКА (не найден). ");
        }

        private void ResetDefaults()
        {
            txtGameExe.Text = @"C:\Program Files (x86)\Steam\steamapps\common\Crysis2Remastered\Bin64\Crysis2Remastered.exe";
            txtGameDir.Text = @"C:\Program Files (x86)\Steam\steamapps\common\Crysis2Remastered";
            txtCrysisProcess.Text = "Crysis2Remastered";
            txtPvzDir.Text = @"C:\Piratik\pvz_fusion_2.7_hyper_melonloader_version\pvz fusion 2.7 hyper,melonloader version";
            txtPvzExe.Text = "PlantsVsZombiesRH.exe";
            txtPvzProcess.Text = "PlantsVsZombiesRH";
            txtOtherExe.Text = "";
            txtOtherProcess.Text = "";
            chkUseOther.Checked = false;
            cmbResolution.SelectedIndex = 1; // 2560x1440
            UpdateResFields();
            lblStatus.ForeColor = Color.DarkGreen;
            lblStatus.Text = "Сброшено к настройкам по умолчанию (Crysis 2 + PvZ). Нажмите «Сохранить».";
        }
    }
}
