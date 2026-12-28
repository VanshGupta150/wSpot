using System;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using wSpot.Services;

namespace wSpot
{
    public partial class EverythingSetupWindow : Window
    {
        private readonly AppDatabase _database;
        private bool _choiceRecorded;

        public EverythingSetupWindow(AppDatabase database)
        {
            InitializeComponent();
            _database = database;
        }

        private void Root_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.OriginalSource is DependencyObject dep)
            {
                DependencyObject? current = dep;
                while (current != null && current != sender)
                {
                    if (current is ButtonBase) return;
                    current = VisualTreeHelper.GetParent(current);
                }
            }

            if (e.ChangedButton == MouseButton.Left)
                DragMove();
        }

        private void Window_KeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key == Key.Escape)
            {
                SnoozeAndClose();
                e.Handled = true;
            }
        }

        private void Install_Click(object sender, RoutedEventArgs e)
        {
            _choiceRecorded = true;
            // Snooze for 7 days so cancelling UAC or waiting to launch Everything won't nag immediately next time.
            EverythingPromptPolicy.RecordSnooze(_database, DateTime.UtcNow);

            if (!EverythingPromptPolicy.LaunchInstallerOrDownloadPage(out string? error) && error is not null)
            {
                MessageBox.Show(error, "wSpot", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            Close();
        }

        private void MaybeLater_Click(object sender, RoutedEventArgs e)
        {
            SnoozeAndClose();
        }

        private void DontAskAgain_Click(object sender, RoutedEventArgs e)
        {
            _choiceRecorded = true;
            EverythingPromptPolicy.RecordDismissed(_database);
            Close();
        }

        private void SnoozeAndClose()
        {
            if (!_choiceRecorded)
            {
                _choiceRecorded = true;
                EverythingPromptPolicy.RecordSnooze(_database, DateTime.UtcNow);
            }

            Close();
        }

        protected override void OnClosed(EventArgs e)
        {
            if (!_choiceRecorded)
                EverythingPromptPolicy.RecordSnooze(_database, DateTime.UtcNow);

            base.OnClosed(e);
        }
    }
}
