using System;
using System.Windows;
using System.Windows.Controls;
using KinectSuite.Core.Data;

namespace KinectSuite.Modules
{
    public partial class DataExplorerPage : UserControl
    {
        public DataExplorerPage()
        {
            InitializeComponent();
            Loaded += (s, e) => RefreshTableList();
        }

        private void Sync_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                Database.SyncFromCsv();
                StatusText.Text = $"Synced at {DateTime.Now:HH:mm:ss}.";
                RefreshTableList();
            }
            catch (Exception ex)
            {
                StatusText.Text = "Sync failed: " + ex.Message;
            }
        }

        private void RefreshTableList()
        {
            try
            {
                var tables = Database.ListTables();
                TablesText.Text = tables.Count == 0 ? "Tables: (none yet - click Sync)" : "Tables: " + string.Join(", ", tables);
            }
            catch (Exception ex)
            {
                TablesText.Text = "Tables: error - " + ex.Message;
            }
        }

        private void Run_Click(object sender, RoutedEventArgs e)
        {
            string sql = SqlBox.Text?.Trim();
            if (string.IsNullOrWhiteSpace(sql)) return;

            try
            {
                var table = Database.RunQuery(sql);
                ResultsGrid.ItemsSource = table.DefaultView;
                StatusText.Text = $"{table.Rows.Count} row(s), {table.Columns.Count} column(s).";
            }
            catch (Exception ex)
            {
                ResultsGrid.ItemsSource = null;
                StatusText.Text = "Query error: " + ex.Message;
            }
        }
    }
}
