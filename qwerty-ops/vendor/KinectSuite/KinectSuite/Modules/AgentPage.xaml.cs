using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core;
using KinectSuite.Core.Ai;
using KinectSuite.Core.Networking;
using KinectSuite.Core.Voice;

namespace KinectSuite.Modules
{
    /// <summary>One line in the model library list.</summary>
    public sealed class CatalogRow
    {
        public string Id { get; set; }
        public string Params { get; set; }
        public string Kinds { get; set; }
        public string Disk { get; set; }
        public string Fit { get; set; }
        public string Installed { get; set; }
        public ModelEntry Entry { get; set; }
    }

    /// <summary>
    /// The control room for the local AI agent team: chat with it and watch what each agent does,
    /// choose which small model plays which role (and download them with progress, Ollama-style),
    /// edit its memory files, schedule its heartbeat jobs, and set how much it may do unasked.
    /// </summary>
    public partial class AgentPage : UserControl, IModulePage
    {
        private readonly ObservableCollection<string> _trace = new ObservableCollection<string>();
        private CancellationTokenSource _cts;
        private bool _loading;
        private bool _loadedOnce;
        private bool _voiceUiChange;
        private List<AgentJob> _jobs = new List<AgentJob>();
        private List<InstalledModel> _installed = new List<InstalledModel>();

        public AgentPage()
        {
            InitializeComponent();
            TraceList.ItemsSource = _trace;

            AgentService.Instance.EventLogged += e => Dispatcher.BeginInvoke(new Action(() => AddTrace(e)));
            AgentScheduler.Instance.JobsChanged += () => Dispatcher.BeginInvoke(new Action(RefreshJobs));
            AgentScheduler.Instance.JobFinished += (job, result) => Dispatcher.BeginInvoke(new Action(() =>
            {
                AppendTrace("⏰ job '" + job.Name + "': " + LlmClient.Clip(result ?? "", 140));
            }));

            VoiceMode.Log += line => Dispatcher.BeginInvoke(new Action(() =>
            {
                VoiceStatusText.Text = line;
                if (line.StartsWith("»") || line.StartsWith("Kin:") || line.StartsWith("(heard)")) AppendChat("🎙 " + line);
            }));

            PresetCombo.SelectionChanged += (s, e) => UpdatePresetHint();
        }

        // ------------------------------------------------------------------ IModulePage

        public void OnActivated()
        {
            _loading = true;
            try
            {
                if (!_loadedOnce) { InitStaticLists(); _loadedOnce = true; }
                AgentEnabledCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiEnabled, false);
                SpeakCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiSpeakReplies, true);
                _voiceUiChange = true;
                HandsFreeCheck.IsChecked = VoiceMode.Assistant.IsRunning;
                _voiceUiChange = false;

                LoadHardware();
                LoadRolesFromConfig();
                LoadVoiceSettings();
                LoadSafety();
                LoadMemory();
                RefreshJobs();
                RefreshAudit();
            }
            finally { _loading = false; }

            _ = RefreshCatalogAsync();
        }

        public void OnDeactivated() { }

        private void InitStaticLists()
        {
            AgentPickCombo.ItemsSource = new[] { "Auto (router)" }.Concat(AgentProfiles.All.Select(p => p.Name)).ToList();
            AgentPickCombo.SelectedIndex = 0;
            AssignRoleCombo.ItemsSource = ModelRoles.AllRoles.Select(r => r.ToString()).ToList();
            AssignRoleCombo.SelectedIndex = 1;
            JobAgentCombo.ItemsSource = AgentProfiles.All.Select(p => p.Name).ToList();
            AutonomyCombo.ItemsSource = new[] { "Ask", "Balanced", "Auto" };
            ToolModeCombo.ItemsSource = new[] { "Auto", "Native", "Json" };
            PresetCombo.DisplayMemberPath = "Name";
            PresetCombo.ItemsSource = LocalModelCatalog.Presets;
            PresetCombo.SelectedItem = LocalModelCatalog.RecommendedPreset(SystemInfo.TotalRamGb);
        }

        // ------------------------------------------------------------------ tabs

        private void ShowTab(string name)
        {
            ChatPanel.Visibility = name == "chat" ? Visibility.Visible : Visibility.Collapsed;
            ModelsPanel.Visibility = name == "models" ? Visibility.Visible : Visibility.Collapsed;
            MemoryPanel.Visibility = name == "memory" ? Visibility.Visible : Visibility.Collapsed;
            SchedulePanel.Visibility = name == "schedule" ? Visibility.Visible : Visibility.Collapsed;
            SafetyPanel.Visibility = name == "safety" ? Visibility.Visible : Visibility.Collapsed;

            Style active = (Style)FindResource("PrimaryButton");
            Style idle = (Style)FindResource("NavButton");
            TabChatButton.Style = name == "chat" ? active : idle;
            TabModelsButton.Style = name == "models" ? active : idle;
            TabMemoryButton.Style = name == "memory" ? active : idle;
            TabScheduleButton.Style = name == "schedule" ? active : idle;
            TabSafetyButton.Style = name == "safety" ? active : idle;

            if (name == "models") _ = RefreshCatalogAsync();
            if (name == "safety") RefreshAudit();
        }

        private void TabChat_Click(object sender, RoutedEventArgs e) => ShowTab("chat");
        private void TabModels_Click(object sender, RoutedEventArgs e) => ShowTab("models");
        private void TabMemory_Click(object sender, RoutedEventArgs e) => ShowTab("memory");
        private void TabSchedule_Click(object sender, RoutedEventArgs e) => ShowTab("schedule");
        private void TabSafety_Click(object sender, RoutedEventArgs e) => ShowTab("safety");

        // ------------------------------------------------------------------ chat

        private void AppendChat(string line)
        {
            ChatBox.AppendText(line + "\n\n");
            ChatBox.ScrollToEnd();
        }

        private static string Icon(AgentEventKind kind)
        {
            switch (kind)
            {
                case AgentEventKind.Start: return "▶";
                case AgentEventKind.Model: return "🧠";
                case AgentEventKind.Thought: return "💭";
                case AgentEventKind.ToolCall: return "🔧";
                case AgentEventKind.ToolResult: return "↩";
                case AgentEventKind.Approval: return "✋";
                case AgentEventKind.Delegate: return "➡";
                case AgentEventKind.Final: return "✔";
                case AgentEventKind.Warning: return "⚠";
                default: return "✖";
            }
        }

        private void AddTrace(AgentEvent e)
        {
            string tool = string.IsNullOrEmpty(e.Tool) ? "" : " " + e.Tool;
            AppendTrace(e.Time.ToString("HH:mm:ss") + " " + Icon(e.Kind) + " [" + e.Agent + "]" + tool + "  " + LlmClient.Clip((e.Text ?? "").Replace("\n", " "), 160));
        }

        private void AppendTrace(string line)
        {
            _trace.Insert(0, line);
            while (_trace.Count > 200) _trace.RemoveAt(_trace.Count - 1);
        }

        private void AgentEnabled_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            bool on = AgentEnabledCheck.IsChecked == true;
            AppConfig.Set(AppConfig.Keys.AiEnabled, on);
            AppConfig.Save();

            if (on)
            {
                try { KinectAgentHost.EnsureEventBus(); } catch { /* sensor missing: gestures just won't work */ }
                if (!ModelRoles.IsConfigured(AiRole.Brain))
                {
                    LiveText.Text = "Enabled, but no model is chosen yet - open the Models tab and pick a preset.";
                    ShowTab("models");
                }
                else LiveText.Text = "Ready.";
            }
            else LiveText.Text = "Agent switched off.";
        }

        private void Speak_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading) return;
            AppConfig.Set(AppConfig.Keys.AiSpeakReplies, SpeakCheck.IsChecked == true);
            AppConfig.Save();
        }

        private void NewChat_Click(object sender, RoutedEventArgs e)
        {
            AgentService.Instance.ClearHistory("ui");
            ChatBox.Clear();
            LiveText.Text = "";
        }

        private void Stop_Click(object sender, RoutedEventArgs e)
        {
            AgentService.Instance.Cancel();
            if (_cts != null) { try { _cts.Cancel(); } catch { } }
        }

        private void InputBox_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
        {
            if (e.Key == System.Windows.Input.Key.Enter) { e.Handled = true; _ = SendAsync(); }
        }

        private void Send_Click(object sender, RoutedEventArgs e) => _ = SendAsync();

        private async Task SendAsync()
        {
            string text = (InputBox.Text ?? "").Trim();
            if (text.Length == 0) return;
            InputBox.Clear();
            AppendChat("You: " + text);

            if (AgentEnabledCheck.IsChecked != true)
            {
                AppendChat("Kin: The agent is switched off. Tick \"Enable the AI agent\" first.");
                return;
            }

            SendButton.IsEnabled = false;
            StopButton.IsEnabled = true;
            LiveText.Text = "thinking...";
            _cts = new CancellationTokenSource();
            string forced = AgentPickCombo.SelectedIndex > 0 ? AgentPickCombo.SelectedItem as string : null;

            try
            {
                var result = await AgentService.Instance.AskAsync(
                    text, "ui", SpeakCheck.IsChecked == true, null,
                    partial => Dispatcher.BeginInvoke(new Action(() => LiveText.Text = partial)),
                    true, _cts.Token, forced);

                string meta = result.Steps > 0
                    ? "   (" + result.Agent + " · " + result.ModelUsed + " · " + result.Steps + " step" + (result.Steps == 1 ? "" : "s") + " · " + result.Elapsed.TotalSeconds.ToString("0.0") + "s" + (result.Escalated ? " · escalated" : "") + ")"
                    : "";
                AppendChat("Kin: " + (string.IsNullOrWhiteSpace(result.Text) ? "(no reply)" : result.Text) + meta);
            }
            catch (Exception ex)
            {
                AppendChat("Kin: something went wrong - " + ex.Message);
            }
            finally
            {
                LiveText.Text = "";
                SendButton.IsEnabled = true;
                StopButton.IsEnabled = false;
                _cts = null;
            }
        }

        private void HandsFree_Changed(object sender, RoutedEventArgs e)
        {
            if (_loading || _voiceUiChange) return;
            _voiceUiChange = true;
            try
            {
                if (HandsFreeCheck.IsChecked == true)
                {
                    if (AgentEnabledCheck.IsChecked != true)
                    {
                        VoiceStatusText.Text = "Enable the AI agent first.";
                        HandsFreeCheck.IsChecked = false;
                        return;
                    }
                    (Window.GetWindow(this) as MainWindow)?.EnsureVoicePage();
                    if (!VoiceMode.StartAssistant()) HandsFreeCheck.IsChecked = false;
                }
                else
                {
                    VoiceMode.StopAssistant();
                    VoiceStatusText.Text = "Hands-free voice stopped.";
                }
            }
            finally { _voiceUiChange = false; }
        }

        // ------------------------------------------------------------------ models

        private void LoadHardware()
        {
            double ram = SystemInfo.TotalRamGb;
            var preset = LocalModelCatalog.RecommendedPreset(ram);
            HardwareText.Text = ram.ToString("0.#", CultureInfo.InvariantCulture) + " GB RAM, " + SystemInfo.CpuThreads + " CPU threads. Suggested: " + preset.Name + ". " +
                                "(If detection is wrong, set AiRamGbOverride in config.ini.)";
            UpdatePresetHint();
        }

        private void UpdatePresetHint()
        {
            var preset = PresetCombo.SelectedItem as HardwarePreset;
            if (preset == null) { PresetHint.Text = ""; return; }
            PresetHint.Text = preset.Hint + "\n" + string.Join("   ", preset.Roles.Select(kv => kv.Key + ": " + kv.Value));
        }

        private void LoadRolesFromConfig()
        {
            var names = _installed.Select(m => m.Name).ToList();
            Fill(FastCombo, AiRole.Fast, names);
            Fill(BrainCombo, AiRole.Brain, names);
            Fill(VisionCombo, AiRole.Vision, names);
            Fill(CoderCombo, AiRole.Coder, names);
            Fill(EmbedCombo, AiRole.Embed, names);
            Fill(EscalationCombo, AiRole.Escalation, names);
            EscalationUrlBox.Text = ModelRoles.ExplicitBaseUrl(AiRole.Escalation);
            EscalationKeyBox.Text = AppConfig.GetSecret(AppConfig.Keys.AiRolePrefix + "Escalation.ApiKey", "");
            RolesStatus.Text = ModelRoles.Describe().Replace("\n", "   |   ");
        }

        private static void Fill(ComboBox box, AiRole role, List<string> installed)
        {
            var items = installed.Concat(LocalModelCatalog.ForRole(role).Select(m => m.Id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            box.ItemsSource = items;
            box.Text = ModelRoles.ExplicitModel(role);
        }

        private async Task RefreshCatalogAsync()
        {
            var admin = OllamaAdmin.FromConfig();
            string version = await admin.VersionAsync();
            List<RunningModel> running = new List<RunningModel>();

            if (version == null)
            {
                _installed = new List<InstalledModel>();
                OllamaStatus.Text = "Ollama is not reachable at " + admin.Root + ". Install it from ollama.com (or run scripts/setup-local-ai.ps1), start it, then press Refresh.";
            }
            else
            {
                try { _installed = await admin.ListInstalledAsync(); } catch { _installed = new List<InstalledModel>(); }
                running = await admin.RunningAsync();
                OllamaStatus.Text = "Ollama " + version + " - " + _installed.Count + " model(s) installed" +
                    (running.Count > 0 ? ", in RAM now: " + string.Join(", ", running.Select(r => r.Name + " (" + (r.SizeBytes / 1073741824.0).ToString("0.0") + " GB)")) : ", none loaded in RAM right now") + ".";
            }

            double ram = SystemInfo.TotalRamGb;
            var rows = new List<CatalogRow>();
            foreach (var entry in LocalModelCatalog.All)
            {
                bool have = _installed.Any(m => LocalModelCatalog.Canonical(m.Name) == LocalModelCatalog.Canonical(entry.Id));
                rows.Add(new CatalogRow
                {
                    Id = entry.Id, Params = entry.Params, Kinds = entry.KindsLabel, Disk = "~" + entry.DiskGb.ToString("0.0") + " GB",
                    Fit = LocalModelCatalog.FitFor(entry, ram).ToString().ToLowerInvariant(), Installed = have ? "yes" : "", Entry = entry,
                });
            }
            foreach (var m in _installed)
            {
                if (LocalModelCatalog.Find(m.Name) != null) continue;
                rows.Add(new CatalogRow { Id = m.Name, Params = m.ParameterSize, Kinds = "(not in the catalog)", Disk = m.SizeGb.ToString("0.0") + " GB", Fit = "", Installed = "yes" });
            }

            CatalogList.ItemsSource = rows.OrderByDescending(r => r.Installed == "yes").ThenBy(r => r.Entry != null ? r.Entry.DiskGb : 99).ToList();

            _loading = true;
            try { LoadRolesFromConfig(); } finally { _loading = false; }
        }

        private void RefreshCatalog_Click(object sender, RoutedEventArgs e) => _ = RefreshCatalogAsync();

        private void CatalogList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var row = CatalogList.SelectedItem as CatalogRow;
            if (row == null || row.Entry == null) { CatalogNote.Text = ""; return; }
            CatalogNote.Text = row.Entry.Note + (row.Entry.Suggested.Length > 0 ? "  Good for: " + string.Join(", ", row.Entry.Suggested) + "." : "");
        }

        private void ApplyPreset_Click(object sender, RoutedEventArgs e)
        {
            var preset = PresetCombo.SelectedItem as HardwarePreset;
            if (preset == null) return;
            ModelRoles.ApplyPreset(preset);
            LoadRolesFromConfig();
            RolesStatus.Text = "Preset applied. Press \"Download its models\" to fetch whatever is missing.   " + RolesStatus.Text;
        }

        private async void InstallPreset_Click(object sender, RoutedEventArgs e)
        {
            var preset = PresetCombo.SelectedItem as HardwarePreset;
            if (preset == null) return;

            ModelRoles.ApplyPreset(preset);
            double total = preset.Roles.Values.Distinct().Sum(id => { var m = LocalModelCatalog.Find(id); return m != null ? m.DiskGb : 1; });
            var go = MessageBox.Show("This downloads the preset's models (about " + total.ToString("0.0") + " GB in total, less for anything already installed). Continue?",
                "Download models", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (go != MessageBoxResult.Yes) return;

            foreach (string id in preset.Roles.Values.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                bool have = _installed.Any(m => LocalModelCatalog.Canonical(m.Name) == LocalModelCatalog.Canonical(id));
                if (!have && !await PullModelAsync(id)) return;
            }
            await RefreshCatalogAsync();
            PullText.Text = "All preset models are installed. Tick \"Enable the AI agent\" on the Chat tab.";
        }

        private async void InstallSelected_Click(object sender, RoutedEventArgs e)
        {
            var row = CatalogList.SelectedItem as CatalogRow;
            if (row == null) { PullText.Text = "Select a model first."; return; }
            if (await PullModelAsync(row.Id)) await RefreshCatalogAsync();
        }

        private async Task<bool> PullModelAsync(string id)
        {
            PullBar.Value = 0;
            PullText.Text = "Downloading " + id + "...";
            var admin = OllamaAdmin.FromConfig();
            bool ok = await admin.PullAsync(id, p => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (p.Error != null) { PullText.Text = "✖ " + id + ": " + p.Error; return; }
                PullBar.Value = p.Percent;
                PullText.Text = id + ": " + p.Status + (p.Total > 0 ? "  " + p.Percent.ToString("0") + "%  (" + (p.Completed / 1048576) + " / " + (p.Total / 1048576) + " MB)" : "");
            })));

            if (ok) PullText.Text = "✔ " + id + " installed.";
            return ok;
        }

        private async void DeleteSelected_Click(object sender, RoutedEventArgs e)
        {
            var row = CatalogList.SelectedItem as CatalogRow;
            if (row == null || row.Installed != "yes") { PullText.Text = "Select an installed model to delete."; return; }
            if (MessageBox.Show("Delete " + row.Id + " from disk?", "Delete model", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;

            bool ok = await OllamaAdmin.FromConfig().DeleteAsync(row.Id);
            PullText.Text = ok ? "Deleted " + row.Id + "." : "Could not delete " + row.Id + ".";
            await RefreshCatalogAsync();
        }

        private void AssignRole_Click(object sender, RoutedEventArgs e)
        {
            var row = CatalogList.SelectedItem as CatalogRow;
            AiRole role;
            if (row == null || !Enum.TryParse(AssignRoleCombo.SelectedItem as string ?? "", out role)) { PullText.Text = "Select a model and a role."; return; }

            ModelRoles.Set(role, row.Id);
            if (role == AiRole.Brain && string.IsNullOrWhiteSpace(AppConfig.Get(AppConfig.Keys.AiBaseUrl, "")))
                AppConfig.Set(AppConfig.Keys.AiBaseUrl, "http://127.0.0.1:11434/v1");
            AppConfig.Save();
            LoadRolesFromConfig();
            PullText.Text = row.Id + " now plays " + role + ".";
        }

        private void SaveRoles_Click(object sender, RoutedEventArgs e)
        {
            ModelRoles.Set(AiRole.Fast, (FastCombo.Text ?? "").Trim());
            ModelRoles.Set(AiRole.Brain, (BrainCombo.Text ?? "").Trim());
            ModelRoles.Set(AiRole.Vision, (VisionCombo.Text ?? "").Trim());
            ModelRoles.Set(AiRole.Coder, (CoderCombo.Text ?? "").Trim());
            ModelRoles.Set(AiRole.Embed, (EmbedCombo.Text ?? "").Trim());
            ModelRoles.Set(AiRole.Escalation, (EscalationCombo.Text ?? "").Trim(), (EscalationUrlBox.Text ?? "").Trim(), (EscalationKeyBox.Text ?? "").Trim());

            if (!string.IsNullOrWhiteSpace(BrainCombo.Text) && string.IsNullOrWhiteSpace(AppConfig.Get(AppConfig.Keys.AiBaseUrl, "")))
                AppConfig.Set(AppConfig.Keys.AiBaseUrl, "http://127.0.0.1:11434/v1");
            AppConfig.Save();
            AgentRunner.ForgetNativeToolSupport();
            RolesStatus.Text = "Saved.   " + ModelRoles.Describe().Replace("\n", "   |   ");
        }

        private async void WarmFast_Click(object sender, RoutedEventArgs e)
        {
            var fast = ModelRoles.Client(AiRole.Fast);
            if (!fast.IsConfigured) { RolesStatus.Text = "Pick a Fast model first."; return; }
            RolesStatus.Text = "Loading " + fast.Model + " into RAM...";
            bool ok = await OllamaAdmin.FromConfig().WarmAsync(fast.Model, "30m");
            RolesStatus.Text = ok ? fast.Model + " is loaded and will stay for 30 minutes of idle time." : "Could not load " + fast.Model + " (is it installed?).";
        }

        private async void UnloadAll_Click(object sender, RoutedEventArgs e)
        {
            var admin = OllamaAdmin.FromConfig();
            var running = await admin.RunningAsync();
            foreach (var m in running) await admin.UnloadAsync(m.Name);
            RolesStatus.Text = running.Count == 0 ? "Nothing was loaded." : "Unloaded " + running.Count + " model(s) from RAM.";
            await RefreshCatalogAsync();
        }

        // ------------------------------------------------------------------ local voice

        private void LoadVoiceSettings()
        {
            WhisperUrlBox.Text = AppConfig.Get(AppConfig.Keys.WhisperEndpoint, "");
            WakeWordBox.Text = AppConfig.Get(AppConfig.Keys.VoiceWakeWord, "kinect");
            PiperExeBox.Text = AppConfig.Get(AppConfig.Keys.PiperExe, "");
            PiperModelBox.Text = AppConfig.Get(AppConfig.Keys.PiperModel, "");
        }

        private void SaveVoice_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.WhisperEndpoint, (WhisperUrlBox.Text ?? "").Trim());
            AppConfig.Set(AppConfig.Keys.VoiceWakeWord, string.IsNullOrWhiteSpace(WakeWordBox.Text) ? "kinect" : WakeWordBox.Text.Trim().ToLowerInvariant());
            AppConfig.Set(AppConfig.Keys.PiperExe, (PiperExeBox.Text ?? "").Trim());
            AppConfig.Set(AppConfig.Keys.PiperModel, (PiperModelBox.Text ?? "").Trim());
            AppConfig.Save();
            VoiceSetupStatus.Text = "Saved. Whisper: " + (LocalSpeech.WhisperConfigured ? "configured" : "not set") + "   Piper: " + (LocalSpeech.PiperConfigured ? "configured" : "not set (Windows voice will be used)");
        }

        private async void TestWhisper_Click(object sender, RoutedEventArgs e)
        {
            SaveVoice_Click(sender, e);
            VoiceSetupStatus.Text = "Contacting Whisper...";
            bool up = await LocalSpeech.WhisperReachableAsync();
            VoiceSetupStatus.Text = up ? "✔ The Whisper server answered at " + LocalSpeech.WhisperEndpoint : "✖ Nothing is answering at " + LocalSpeech.WhisperEndpoint + " - start whisper-server (see docs/LOCAL_AI.md).";
        }

        private void TestSpeak_Click(object sender, RoutedEventArgs e)
        {
            SaveVoice_Click(sender, e);
            AiToolRegistry.Speak("Hello, I'm Kin. Raise your right hand to approve things, left hand to say no.");
        }

        // ------------------------------------------------------------------ memory

        private void LoadMemory()
        {
            var mem = AgentMemory.Instance;
            string soul = mem.Soul;                              // creates the files if they don't exist yet
            SoulBox.Text = File.ReadAllText(AgentPaths.Soul);
            UserBox.Text = File.ReadAllText(AgentPaths.User);

            var items = mem.All();
            MemoryList.Items.Clear();
            foreach (var item in items.OrderByDescending(i => i.Created)) MemoryList.Items.Add("[" + item.Id + "] " + item.Text);
            MemoryCountText.Text = items.Count + " remembered fact(s). Stored as plain markdown in " + AgentPaths.Root +
                                   " - you can edit MEMORY.md by hand, or open it in Obsidian.";
        }

        private void MemoryAdd_Click(object sender, RoutedEventArgs e)
        {
            string text = (MemoryAddBox.Text ?? "").Trim();
            if (text.Length < 3) return;
            AgentMemory.Instance.Remember(text);
            MemoryAddBox.Clear();
            LoadMemory();
        }

        private void MemoryForget_Click(object sender, RoutedEventArgs e)
        {
            string line = MemoryList.SelectedItem as string;
            if (line == null) return;
            var m = Regex.Match(line, @"^\[([0-9a-f]{6})\]");
            if (m.Success) AgentMemory.Instance.Forget(m.Groups[1].Value);
            LoadMemory();
        }

        private void OpenMemoryFolder_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start("explorer.exe", AgentPaths.Root); } catch { }
        }

        private void SaveSoul_Click(object sender, RoutedEventArgs e)
        {
            File.WriteAllText(AgentPaths.Soul, SoulBox.Text ?? "");
            MemoryCountText.Text = "SOUL.md saved.";
        }

        private void SaveUser_Click(object sender, RoutedEventArgs e)
        {
            File.WriteAllText(AgentPaths.User, UserBox.Text ?? "");
            MemoryCountText.Text = "USER.md saved.";
        }

        // ------------------------------------------------------------------ schedule

        private void RefreshJobs()
        {
            string selectedId = SelectedJob() != null ? SelectedJob().Id : null;
            _jobs = AgentScheduler.Instance.Jobs;
            QuietHoursBox.Text = AppConfig.Get(AppConfig.Keys.AiQuietHours, "");

            _loading = true;
            try
            {
                JobList.Items.Clear();
                foreach (var j in _jobs) JobList.Items.Add(j.ToString());
                int index = selectedId == null ? -1 : _jobs.FindIndex(j => j.Id == selectedId);
                JobList.SelectedIndex = index;
            }
            finally { _loading = false; }
            if (JobList.SelectedIndex < 0) ClearJobEditor();
        }

        private AgentJob SelectedJob()
        {
            int i = JobList.SelectedIndex;
            return i >= 0 && i < _jobs.Count ? _jobs[i] : null;
        }

        private void ClearJobEditor()
        {
            JobNameBox.Text = JobWhenBox.Text = JobPromptBox.Text = "";
            JobEnabledCheck.IsChecked = JobSpeakCheck.IsChecked = false;
            JobWhenHint.Text = "Select a job to edit it.";
            JobResultText.Text = "";
        }

        private void JobList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            var job = SelectedJob();
            if (job == null) { ClearJobEditor(); return; }

            JobNameBox.Text = job.Name;
            JobPromptBox.Text = job.Prompt;
            JobEnabledCheck.IsChecked = job.Enabled;
            JobSpeakCheck.IsChecked = job.Speak;
            JobAgentCombo.SelectedItem = job.Agent;

            switch (job.Kind)
            {
                case JobKind.Interval: JobWhenBox.Text = job.IntervalMinutes.ToString(); JobWhenHint.Text = "Minutes between runs."; break;
                case JobKind.Daily: JobWhenBox.Text = job.TimeOfDay + (string.IsNullOrWhiteSpace(job.Days) ? "" : " " + job.Days); JobWhenHint.Text = "Time of day as HH:mm, optionally followed by weekdays, e.g. 07:30 Mon,Tue,Wed"; break;
                case JobKind.Gesture: JobWhenBox.Text = job.Gesture; JobWhenHint.Text = "Gesture name (e.g. Jump, Wave, SwipeLeft, HandsUp) or Any. {gesture} and {side} can be used in the prompt."; break;
                case JobKind.FileDrop: JobWhenBox.Text = job.WatchFolder; JobWhenHint.Text = "Folder to watch. {file} in the prompt becomes the new file's path (the agent can only read files inside its workspace folder)."; break;
                case JobKind.Once: JobWhenBox.Text = job.RunAt.HasValue ? job.RunAt.Value.ToString("yyyy-MM-dd HH:mm") : ""; JobWhenHint.Text = "One-off reminder time (yyyy-MM-dd HH:mm)."; break;
                default: JobWhenBox.Text = ""; JobWhenHint.Text = job.Describe() + "."; break;
            }

            JobResultText.Text = job.LastRun.HasValue ? "Last run " + job.LastRun.Value.ToString("yyyy-MM-dd HH:mm") + ": " + job.LastResult : "Never run.";
        }

        private void SaveJob_Click(object sender, RoutedEventArgs e)
        {
            var job = SelectedJob();
            if (job == null) return;

            job.Name = string.IsNullOrWhiteSpace(JobNameBox.Text) ? job.Name : JobNameBox.Text.Trim();
            job.Prompt = JobPromptBox.Text ?? "";
            job.Enabled = JobEnabledCheck.IsChecked == true;
            job.Speak = JobSpeakCheck.IsChecked == true;
            if (JobAgentCombo.SelectedItem is string agent) job.Agent = agent;

            string when = (JobWhenBox.Text ?? "").Trim();
            switch (job.Kind)
            {
                case JobKind.Interval: { int n; if (int.TryParse(when, out n) && n > 0) job.IntervalMinutes = n; break; }
                case JobKind.Daily:
                    {
                        var parts = when.Split(new[] { ' ' }, 2, StringSplitOptions.RemoveEmptyEntries);
                        TimeSpan t;
                        if (parts.Length > 0 && TimeSpan.TryParse(parts[0], CultureInfo.InvariantCulture, out t)) job.TimeOfDay = t.ToString(@"hh\:mm");
                        job.Days = parts.Length > 1 ? parts[1] : "";
                        break;
                    }
                case JobKind.Gesture: job.Gesture = when; break;
                case JobKind.FileDrop: job.WatchFolder = when; break;
                case JobKind.Once: { DateTime d; if (DateTime.TryParse(when, CultureInfo.InvariantCulture, DateTimeStyles.None, out d)) { job.RunAt = d; job.LastRun = null; } break; }
            }

            AgentScheduler.Instance.Save();
            JobResultText.Text = "Saved.";
        }

        private async void RunJob_Click(object sender, RoutedEventArgs e)
        {
            var job = SelectedJob();
            if (job == null) return;
            if (!AppConfig.GetBool(AppConfig.Keys.AiEnabled, false)) { JobResultText.Text = "Enable the AI agent first (Chat tab)."; return; }

            JobResultText.Text = "Running...";
            try
            {
                await AgentScheduler.Instance.RunNowAsync(job.Id);
                var fresh = AgentScheduler.Instance.Find(job.Id);
                JobResultText.Text = fresh != null ? "Result: " + fresh.LastResult : "Done.";
            }
            catch (Exception ex) { JobResultText.Text = "Failed: " + ex.Message; }
        }

        private void DeleteJob_Click(object sender, RoutedEventArgs e)
        {
            var job = SelectedJob();
            if (job == null) return;
            if (MessageBox.Show("Delete the job \"" + job.Name + "\"?", "Delete job", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            AgentScheduler.Instance.Remove(job.Id);
        }

        private void QuickAdd_Click(object sender, RoutedEventArgs e)
        {
            AgentJob job; string error;
            if (!ScheduleParser.TryParse(QuickWhenBox.Text, DateTime.Now, out job, out error)) { JobResultText.Text = error; return; }
            if (string.IsNullOrWhiteSpace(QuickPromptBox.Text)) { JobResultText.Text = "Write what it should do or say."; return; }

            job.Prompt = QuickPromptBox.Text.Trim();
            job.Name = LlmClient.Clip(job.Prompt, 40);
            job.Agent = "chief";
            AgentScheduler.Instance.Add(job);
            QuickWhenBox.Clear(); QuickPromptBox.Clear();
            JobResultText.Text = "Added: " + job.Name + " (" + job.Describe() + ").";
        }

        private void SaveQuiet_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.AiQuietHours, (QuietHoursBox.Text ?? "").Trim());
            AppConfig.Save();
            JobResultText.Text = "Quiet hours saved.";
        }

        // ------------------------------------------------------------------ safety

        private static string AutonomyText(string level)
        {
            switch (level)
            {
                case "Ask": return "Ask: every action that changes anything needs your yes - safest.";
                case "Auto": return "Auto: nothing asks. Only for a dedicated machine you are happy for the agent to run on.";
                default: return "Balanced: reversible actions (switch page, volume, remember) just happen; anything that types, sends keys, runs JavaScript, writes files, reaches the network or publishes to MQTT asks first.";
            }
        }

        private void LoadSafety()
        {
            AutonomyCombo.SelectedItem = ApprovalBroker.CurrentAutonomy.ToString();
            AutonomyNote.Text = AutonomyText(ApprovalBroker.CurrentAutonomy.ToString());
            ToolModeCombo.SelectedItem = AppConfig.Get(AppConfig.Keys.AiToolMode, "Auto");
            ControlToolsCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.McpAllowControlTools, false);
            FastIntentsCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiFastIntents, true);
            RouterCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiUseRouterModel, true);
            CascadeCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiCascade, true);
            MemoryCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiMemoryEnabled, true);
            ThinkingCheck.IsChecked = AppConfig.GetBool(AppConfig.Keys.AiThinking, false);
            MaxStepsBox.Text = AppConfig.GetInt(AppConfig.Keys.AiMaxSteps, 6).ToString();
            ApprovalTimeoutBox.Text = AppConfig.GetInt(AppConfig.Keys.AiApprovalTimeoutSec, 30).ToString();
            WebAllowBox.Text = AppConfig.Get(AppConfig.Keys.AiWebAllowlist, "");
            TokenBox.Text = AppConfig.LocalAuthToken;
        }

        private void Autonomy_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_loading) return;
            string level = AutonomyCombo.SelectedItem as string;
            if (level == null) return;

            if (level == "Auto")
            {
                var sure = MessageBox.Show(
                    "Auto lets the agent type, press keys, run JavaScript in your browser, write files and publish to MQTT without asking.\n\n" +
                    "Only choose this on a dedicated machine that holds nothing sensitive. Use Auto?",
                    "Turn off approvals?", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
                if (sure != MessageBoxResult.Yes)
                {
                    _loading = true;
                    AutonomyCombo.SelectedItem = ApprovalBroker.CurrentAutonomy.ToString();
                    _loading = false;
                    return;
                }
            }

            AppConfig.Set(AppConfig.Keys.AiAutonomy, level);
            AppConfig.Save();
            AutonomyNote.Text = AutonomyText(level);
        }

        private void SaveSafety_Click(object sender, RoutedEventArgs e)
        {
            AppConfig.Set(AppConfig.Keys.AiToolMode, ToolModeCombo.SelectedItem as string ?? "Auto");
            AppConfig.Set(AppConfig.Keys.McpAllowControlTools, ControlToolsCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiFastIntents, FastIntentsCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiUseRouterModel, RouterCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiCascade, CascadeCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiMemoryEnabled, MemoryCheck.IsChecked == true);
            AppConfig.Set(AppConfig.Keys.AiThinking, ThinkingCheck.IsChecked == true);

            int steps, timeout;
            AppConfig.Set(AppConfig.Keys.AiMaxSteps, int.TryParse(MaxStepsBox.Text, out steps) ? Math.Max(1, Math.Min(12, steps)) : 6);
            AppConfig.Set(AppConfig.Keys.AiApprovalTimeoutSec, int.TryParse(ApprovalTimeoutBox.Text, out timeout) ? Math.Max(5, Math.Min(300, timeout)) : 30);
            AppConfig.Set(AppConfig.Keys.AiWebAllowlist, (WebAllowBox.Text ?? "").Trim());
            AppConfig.Save();
            AgentRunner.ForgetNativeToolSupport();
            SafetyStatus.Text = "Saved.";
        }

        private void CopyToken_Click(object sender, RoutedEventArgs e)
        {
            try { Clipboard.SetText(TokenBox.Text); SafetyStatus.Text = "Token copied."; }
            catch { SafetyStatus.Text = "Could not reach the clipboard - select the text and copy it by hand."; }
        }

        private void RegenToken_Click(object sender, RoutedEventArgs e)
        {
            if (MessageBox.Show("Existing MCP clients and webhooks will stop working until you give them the new token. Continue?",
                "Regenerate token", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            AppConfig.SetSecret(AppConfig.Keys.LocalAuthToken, AppConfig.NewToken());
            AppConfig.Save();
            TokenBox.Text = AppConfig.LocalAuthToken;
            SafetyStatus.Text = "New token generated.";
        }

        private void RefreshAudit_Click(object sender, RoutedEventArgs e) => RefreshAudit();

        private void RefreshAudit()
        {
            AuditList.Items.Clear();
            foreach (string line in AuditLog.Tail(100))
            {
                var o = MiniJson.AsObject(MiniJson.Parse(line));
                if (o == null) continue;
                string t = MiniJson.AsString(MiniJson.Get(o, "t")) ?? "";
                DateTime when;
                string time = DateTime.TryParse(t, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out when) ? when.ToLocalTime().ToString("MM-dd HH:mm:ss") : t;
                AuditList.Items.Add(time + "  " + (MiniJson.AsString(MiniJson.Get(o, "agent")) ?? "") + "  " + (MiniJson.AsString(MiniJson.Get(o, "tool")) ?? "") +
                                    "  [" + (MiniJson.AsString(MiniJson.Get(o, "outcome")) ?? "") + "]  " + LlmClient.Clip(MiniJson.AsString(MiniJson.Get(o, "detail")) ?? "", 90));
            }
            if (AuditList.Items.Count == 0) AuditList.Items.Add("(nothing yet)");
        }
    }
}
