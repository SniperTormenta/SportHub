using SportHubBase.Interfaces;
using SportHubBase.Models;
using SportHubBase.View;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SportHubBase
{
    public partial class MainWindow : Window
    {
        private readonly IStorage _storage;
        private readonly Dictionary<Guid, TournamentWindow> _tournamentWindows = new Dictionary<Guid, TournamentWindow>();
        private void CreateBackup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.SaveFileDialog { Filter = "Резервная копия SportHub (*.db)|*.db", FileName = "SportHub-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".db" };
            if (dialog.ShowDialog() != true) return;
            try
            {
                var db = App.Container.GetInstance<SportHubBase.Services.SqliteDatabaseService>();
                SportHubBase.Services.DatabaseBackupService.CopyDatabase(db.DatabasePath, dialog.FileName);
                MessageBox.Show("Резервная копия сохранена.");
            }
            catch (Exception ex) { SportHubBase.Services.ErrorLog.Write("Создание резервной копии", ex); MessageBox.Show(SportHubBase.Services.ErrorLog.UserMessage(ex)); }
        }

        private void RestoreBackup_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new Microsoft.Win32.OpenFileDialog { Filter = "Резервная копия SportHub (*.db)|*.db" };
            if (dialog.ShowDialog() != true) return;
            if (MessageBox.Show("Локальные данные будут заменены резервной копией при следующем запуске. Данные на сервере не изменятся. Приложение закроется; текущая база будет автоматически сохранена перед восстановлением. Продолжить?", "Восстановление", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            try
            {
                var db = App.Container.GetInstance<SportHubBase.Services.SqliteDatabaseService>();
                db.Backups.StageRestore(dialog.FileName);
                Application.Current.Shutdown();
            }
            catch (Exception ex) { SportHubBase.Services.ErrorLog.Write("Подготовка восстановления", ex); MessageBox.Show(SportHubBase.Services.ErrorLog.UserMessage(ex)); }
        }
        private readonly IUpdateService _updateService;
        private List<Tournament> _allTournaments = new List<Tournament>();
        public ObservableCollection<Tournament> Tournaments { get; set; } = new ObservableCollection<Tournament>();

        public MainWindow()
        {
            InitializeComponent();
            WindowState = WindowState.Maximized;
            DataContext = this;

            _storage = App.Container.GetInstance<IStorage>();
            _updateService = App.Container.GetInstance<IUpdateService>();

            Loaded += MainWindow_Loaded;
        }

        private void MainWindow_Loaded(object sender, RoutedEventArgs e)
        {
            TxtAppVersion.Text = string.Format("SportHub v{0}", System.Reflection.Assembly.GetExecutingAssembly().GetName().Version);
            _updateService.CheckForUpdatesInBackground();

            LoadTournamentsFromDatabase();

            double screenWidth = SystemParameters.WorkArea.Width;
            double screenHeight = SystemParameters.WorkArea.Height;

            double targetWidth = screenWidth * 0.94;
            double targetHeight = screenHeight * 0.92;

            Width = Math.Max(targetWidth, MinWidth);
            Height = Math.Max(targetHeight, MinHeight);

            Left = (screenWidth - Width) / 2;
            Top = (screenHeight - Height) / 2;
        }

        private void LoadTournamentsFromDatabase()
        {
            try
            {
                var loaded = _storage.LoadTournaments();
                _allTournaments = loaded ?? new List<Tournament>();
                ApplyFilters();
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    string.Format("Ошибка загрузки турниров: {0}", ex.Message),
                    "Ошибка",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        private void ApplyFilters()
        {
            if (Tournaments == null) return;

            string search = SearchTextBox != null && SearchTextBox.Text != null
                ? SearchTextBox.Text.Trim()
                : string.Empty;

            string selectedSport = "Любой спорт";
            if (SportFilterComboBox != null && SportFilterComboBox.SelectedItem is ComboBoxItem sportItem && sportItem.Content != null)
            {
                selectedSport = sportItem.Content.ToString();
            }

            string selectedStorage = "Все турниры";
            if (StorageFilterComboBox != null && StorageFilterComboBox.SelectedItem is ComboBoxItem storageItem && storageItem.Content != null)
            {
                selectedStorage = storageItem.Content.ToString();
            }

            IEnumerable<Tournament> filtered = _allTournaments;

            if (!string.IsNullOrWhiteSpace(search))
            {
                filtered = filtered.Where(t =>
                    (t.Name != null && t.Name.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (t.City != null && t.City.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) ||
                    (t.OwnerName != null && t.OwnerName.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0));
            }

            if (!string.Equals(selectedSport, "Любой спорт", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(t => string.Equals(t.SportType, selectedSport, StringComparison.OrdinalIgnoreCase));
            }

            if (string.Equals(selectedStorage, "Локальные", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(t => !t.IsRemote);
            }
            else if (string.Equals(selectedStorage, "Удалённые (Сервер)", StringComparison.OrdinalIgnoreCase))
            {
                filtered = filtered.Where(t => t.IsRemote);
            }

            Tournaments.Clear();
            foreach (var t in filtered)
            {
                Tournaments.Add(t);
            }
        }

        private void SearchTextBox_TextChanged(object sender, TextChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void SportFilterComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            ApplyFilters();
        }

        private void RefreshButton_Click(object sender, RoutedEventArgs e)
        {
            LoadTournamentsFromDatabase();
        }

        private void AddTurnament_Click(object sender, RoutedEventArgs e)
        {
            var createWindow = new CreateTournamentWindow();
            createWindow.Owner = this;
            createWindow.ShowDialog();
            LoadTournamentsFromDatabase();
        }

        private void ConnectRemoteButton_Click(object sender, RoutedEventArgs e)
        {
            var connectWindow = new ConnectRemoteTournamentWindow
            {
                Owner = this
            };
            if (connectWindow.ShowDialog() == true)
            {
                LoadTournamentsFromDatabase();
            }
        }

        private void TournamentItem_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is FrameworkElement element && element.Tag is Guid tournamentId)
            {
                if (_tournamentWindows.TryGetValue(tournamentId, out var existingWindow))
                {
                    if (existingWindow.WindowState == WindowState.Minimized)
                        SystemCommands.RestoreWindow(existingWindow);
                    existingWindow.Activate();
                    existingWindow.Focus();
                    return;
                }

                var tournamentWindow = new TournamentWindow(tournamentId);
                _tournamentWindows.Add(tournamentId, tournamentWindow);
                tournamentWindow.Closed += (s, args) =>
                {
                    _tournamentWindows.Remove(tournamentId);
                    LoadTournamentsFromDatabase();
                };
                try
                {
                    tournamentWindow.Show();
                }
                catch
                {
                    _tournamentWindows.Remove(tournamentId);
                    throw;
                }
            }
        }

        private void CheckUpdatesButton_Click(object sender, RoutedEventArgs e)
        {
            _updateService.CheckForUpdatesManual(this);
        }
    }
}
