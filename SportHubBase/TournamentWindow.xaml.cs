using System;
using System.Windows;
using System.Threading.Tasks;
using SportHubBase.Services;
using SportHubBase.Interfaces;
using SportHubBase.ViewModels;

namespace SportHubBase
{
    public partial class TournamentWindow : Window
    {
        private readonly Guid _tournamentId;
        private bool _loadStarted;
        private bool _closed;

        public TournamentWindow(Guid tournamentId)
        {
            if (tournamentId == Guid.Empty)
                throw new ArgumentException("Tournament ID cannot be empty", nameof(tournamentId));

            InitializeComponent();
            _tournamentId = tournamentId;
            Loaded += TournamentWindow_Loaded;
            Closed += (sender, args) => _closed = true;
        }

        private async void TournamentWindow_Loaded(object sender, RoutedEventArgs e)
        {
            if (_loadStarted) return;
            _loadStarted = true;
            // Получаем размеры рабочей области экрана (без панели задач)
            double screenWidth = SystemParameters.WorkArea.Width;
            double screenHeight = SystemParameters.WorkArea.Height;

            // Задаём размер окна — например, 95% от экрана, чтобы оставались видимыми границы
            Width = screenWidth * 0.95;
            Height = screenHeight * 0.95;

            // Центрируем окно (хотя WindowStartupLocation="CenterScreen" уже это делает,
            // но на случай, если размер изменился)
            Left = (screenWidth - Width) / 2;
            Top = (screenHeight - Height) / 2;

            try
            {
                var storage = App.Container.GetInstance<IStorage>();
                // Только загрузка данных и проверка сессии выполняются вне UI-потока.
                // Коллекции WPF и ViewModel создаются после await в потоке окна.
                var loaded = await Task.Run(() =>
                {
                    var tournament = storage.GetTournamentById(_tournamentId);
                    if (tournament == null) throw new InvalidOperationException("Турнир не найден.");
                    return Tuple.Create(tournament, storage.IsTournamentEditable(tournament));
                });
                if (_closed) return;

                DataContext = new TournamentViewModel(_tournamentId, storage,
                    App.Container.GetInstance<IScheduleStrategyFactory>(),
                    App.Container.GetInstance<IResultsProviderFactory>(),
                    App.Container.GetInstance<IStatisticsCalculatorFactory>(),
                    App.Container.GetInstance<IImageEncoderStrategyFactory>(),
                    App.Container.GetInstance<IMatchService>(),
                    App.Container.GetInstance<IExcelService>(),
                    App.Container.GetInstance<ITournamentJsonExportService>(), loaded.Item1, loaded.Item2);
                TournamentContent.Visibility = Visibility.Visible;
                LoadingPanel.Visibility = Visibility.Collapsed;
            }
            catch (Exception ex)
            {
                ErrorLog.Write("Открытие турнира", ex);
                if (_closed) return;
                LoadingProgress.Visibility = Visibility.Collapsed;
                LoadingTitle.Text = "Не удалось открыть турнир";
                LoadingMessage.Text = ErrorLog.UserMessage(ex) + " Закройте окно и повторите открытие.";
            }
        }

        private void TabControl_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
        {
            if (e.Source is System.Windows.Controls.TabControl tabControl)
            {
                var selectedTab = tabControl.SelectedItem as System.Windows.Controls.TabItem;
                if (selectedTab != null && selectedTab.Header.ToString() == "Результаты")
                {
                    // Обновляем результаты при переключении на вкладку "Результаты"
                    var viewModel = DataContext as TournamentViewModel;
                    viewModel?.RefreshResults();
                }
            }
        }
    }
}
