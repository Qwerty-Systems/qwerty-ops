using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using KinectSuite.Core;
using KinectSuite.Core.Automation;

namespace KinectSuite.Modules
{
    public partial class AutomationPage : UserControl
    {
        public AutomationPage()
        {
            InitializeComponent();
            GestureCombo.ItemsSource = new[] { "Any gesture" }.Concat(Enum.GetNames(typeof(GestureType))).ToList();
            GestureCombo.SelectedIndex = 0;
            ActionCombo.ItemsSource = Enum.GetNames(typeof(AutomationActionType));
            ActionCombo.SelectedIndex = 0;

            AutomationEngine.LogUpdated += (s, e) => Dispatcher.Invoke(RefreshLog);
            Loaded += (s, e) => { RefreshRules(); RefreshLog(); RefreshEngineStatus(); };
        }

        private void RefreshEngineStatus()
        {
            if (!AutomationEngine.IsRunning)
            {
                EngineStatus.Text = "Stopped";
                EngineButton.Content = "Start Automation";
                return;
            }

            EngineStatus.Text = AutomationEngine.IsWatchingGestures
                ? "Running - watching every gesture in the app"
                : "Running, but the gesture stream is not live. Press Stop then Start, or start the Event Bus on the Integrations page.";
            EngineButton.Content = "Stop Automation";
        }

        private void EngineButton_Click(object sender, RoutedEventArgs e)
        {
            if (AutomationEngine.IsRunning) AutomationEngine.Stop();
            else AutomationEngine.Start();
            RefreshEngineStatus();
        }

        private void AddRule_Click(object sender, RoutedEventArgs e)
        {
            var rule = new AutomationRule
            {
                GestureType = GestureCombo.SelectedIndex <= 0 ? (GestureType?)null : (GestureType)Enum.Parse(typeof(GestureType), (string)GestureCombo.SelectedItem),
                ActionType = (AutomationActionType)Enum.Parse(typeof(AutomationActionType), (string)ActionCombo.SelectedItem),
                Target = TargetBox.Text.Trim(),
                Payload = PayloadBox.Text,
                CooldownSeconds = double.TryParse(CooldownBox.Text, out var c) ? c : 2.0,
            };

            var rules = AutomationEngine.LoadRules();
            rules.Add(rule);
            AutomationEngine.SaveRules(rules);
            RefreshRules();
        }

        private void RefreshRules()
        {
            var rules = AutomationEngine.LoadRules();
            RulesList.Items.Clear();
            NoRulesText.Visibility = rules.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

            foreach (var rule in rules)
            {
                var row = new Border { Background = (Brush)FindResource("BgPanelBrush"), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0, 0, 0, 8) };
                var grid = new Grid();
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var text = new TextBlock { Text = rule.Description, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(text, 0);

                var enabledCheck = new CheckBox { IsChecked = rule.Enabled, Content = "Enabled", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 10, 0) };
                enabledCheck.Checked += (s, e) => ToggleRule(rule.Id, true);
                enabledCheck.Unchecked += (s, e) => ToggleRule(rule.Id, false);
                Grid.SetColumn(enabledCheck, 1);

                var deleteButton = new Button { Content = "Remove", Style = (Style)FindResource("NavButton") };
                deleteButton.Click += (s, e) => RemoveRule(rule.Id);
                Grid.SetColumn(deleteButton, 2);

                grid.Children.Add(text);
                grid.Children.Add(enabledCheck);
                grid.Children.Add(deleteButton);
                row.Child = grid;
                RulesList.Items.Add(row);
            }
        }

        private void ToggleRule(string id, bool enabled)
        {
            var rules = AutomationEngine.LoadRules();
            var rule = rules.FirstOrDefault(r => r.Id == id);
            if (rule == null) return;
            rule.Enabled = enabled;
            AutomationEngine.SaveRules(rules);
        }

        private void RemoveRule(string id)
        {
            var rules = AutomationEngine.LoadRules();
            rules.RemoveAll(r => r.Id == id);
            AutomationEngine.SaveRules(rules);
            RefreshRules();
        }

        private void RefreshLog()
        {
            LogList.Items.Clear();
            foreach (var line in AutomationEngine.RecentLog)
                LogList.Items.Add(new TextBlock { Text = line, Style = (Style)FindResource("SubHeaderText"), Margin = new Thickness(0, 0, 0, 4) });
        }
    }
}
