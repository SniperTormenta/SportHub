// ViewModels/TournamentViewModel.cs

// Вынести текущий расчёт из UpdateResultsFromMatches() в VolleyballResultsCalculator.
// Создать фабрику и интерфейс.
// Изменить VM на использование калькулятора.
// Добавить заглушки для футбола/баскетбола (пока сообщение "в разработке").
// По мере необходимости реализовать другие калькуляторы.
using SportHubBase.Interfaces;
using SportHubBase.Models;
using SportHubBase.Services.Scheduling;
using SportHubBase.View;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using SportHubBase.Services.Results;
using SportHubBase.Services.Statistics;
using SportHubBase.Services.Results.Data;
using SportHubBase.Services.Export;
using SportHubBase.Services;

namespace SportHubBase.ViewModels
{
    
    /// Центральная ViewModel для окна турнира (TournamentWindow.xaml).
    /// Управляет текущим турниром: команды, расписание (паттерн "Стратегия"), результаты (шахматная таблица с итальянской системой), статистика.
    /// Наследует BaseViewModel для уведомлений и команд (MVVM).
    /// ObservableCollection для динамического обновления UI (списки команд/матчей/таблицы).
    /// В архитектуре: Вызывает JsonStorage для загрузки/сохранения, фабрику Scheduling для генерации Matches, открывает вспомогательные окна (AddTeamWindow, MatchDetailsWindow).
    /// Улучшения: Инжектировать JsonStorage через конструктор (IoC); вынести длинные методы (UpdateResultsFromMatches) в отдельный сервис расчёта результатов; добавить async для сохранения; обработку ошибок (try/catch в Save).
    public class TournamentViewModel : BaseViewModel
    {
        /// Сервис хранения. Инжектируется через конструктор.
        private readonly IStorage _storage;
        private readonly TournamentOperationsService _operations;

        /// Фабрика стратегий расписания. Инжектируется через конструктор.
        private readonly IScheduleStrategyFactory _scheduleFactory;

        /// Фабрика калькуляторов результатов. Инжектируется через конструктор.
        private readonly IResultsProviderFactory _resultsFactory;

        /// Фабрика калькуляторов статистики. Инжектируется через конструктор.
        private readonly IStatisticsCalculatorFactory _statisticsFactory;

        /// Сервис матчей. Инжектируется через конструктор.
        private readonly IMatchService _matchService;

        /// Сервис Excel. Инжектируется через конструктор.
        private readonly IExcelService _excelService;

        /// Сервис экспорта турнира в JSON. Инжектируется через конструктор.
        private readonly ITournamentJsonExportService _jsonExportService;

        private ScheduleViewModel _scheduleVM;
        public ScheduleViewModel ScheduleVM
        {
            get => _scheduleVM;
            private set
            {
                if (_scheduleVM != value)
                {
                    _scheduleVM = value;
                    OnPropertyChanged();
                }
            }
        }

        /// Фабрика стратегий кодирования изображений. Инжектируется через конструктор.
        private readonly IImageEncoderStrategyFactory _imageEncoderFactory;

        
        /// Текущий турнир (Model). Биндится к UI для заголовков/дат.
        public Tournament CurrentTournament { get; private set; }
        
        private bool _canEdit;
        public bool CanEdit
        {
            get => _canEdit;
            private set
            {
                if (_canEdit != value)
                {
                    _canEdit = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsReadOnly));
                    OnPropertyChanged(nameof(ShowUnlockOrganizerButton));
                    OnPropertyChanged(nameof(ShowLockOrganizerButton));
                    OnPropertyChanged(nameof(StorageStatusText));
                    OnPropertyChanged(nameof(CanEditRoundRobin));
                    OnPropertyChanged(nameof(CanDrawGroups));
                }
            }
        }

        public bool IsReadOnly => !CanEdit;

        public bool IsRoundRobin => CurrentTournament != null && string.Equals(CurrentTournament.Type, "Круговой", StringComparison.OrdinalIgnoreCase);
        public bool CanEditRoundRobin => CanEdit && IsRoundRobin;
        public bool HasSelfCellImage => CurrentTournament != null && !string.IsNullOrWhiteSpace(CurrentTournament.LogoUrl);
        public string SelfCellImageData => CurrentTournament != null ? CurrentTournament.LogoUrl : string.Empty;

        public string SelfCellImageStatusText
        {
            get
            {
                string data = SelfCellImageData;
                if (string.IsNullOrWhiteSpace(data))
                    return "Не выбрано (стандартное перекрестие)";
                if (string.Equals(data, "preset:volleyball", StringComparison.OrdinalIgnoreCase))
                    return "Выбрано: Волейбольный мяч (встроенная иконка)";
                if (string.Equals(data, "preset:football", StringComparison.OrdinalIgnoreCase))
                    return "Выбрано: Футбольный мяч (встроенная иконка)";
                if (string.Equals(data, "preset:basketball", StringComparison.OrdinalIgnoreCase))
                    return "Выбрано: Баскетбольный мяч (встроенная иконка)";
                return "Выбрано: Пользовательское изображение";
            }
        }

        public string SelfCellImageLimitHint => "Ограничение размера: от 16×16 до 512×512 пикселей (PNG, JPG, BMP). Картинка автоматически центрируется и гарантированно вписывается в ячейку (57×60 пикс.).";

        public ICommand SelectSelfCellImageCommand { get; private set; }
        public ICommand SetPresetSelfCellImageCommand { get; private set; }
        public ICommand ClearSelfCellImageCommand { get; private set; }
        public ICommand OnSelfCellClickCommand { get; private set; }

        public bool IsRemote => CurrentTournament != null && CurrentTournament.IsRemote;
        public bool IsOfflineCache => CurrentTournament != null && CurrentTournament.IsRemote && CurrentTournament.IsOfflineCache;
        public bool ShowUnlockOrganizerButton => IsRemote && !IsOfflineCache && !CanEdit;
        public bool ShowLockOrganizerButton => IsRemote && CanEdit;

        public string StorageStatusText
        {
            get
            {
                if (CurrentTournament == null) return string.Empty;
                if (!CurrentTournament.IsRemote)
                    return "💻 Локальный турнир (полный доступ)";

                string server = string.IsNullOrWhiteSpace(CurrentTournament.ServerAddress) ? "localhost" : CurrentTournament.ServerAddress;
                if (CurrentTournament.IsOfflineCache)
                    return string.Format("⚡ Оффлайн-кэш ({0}) — только просмотр", server);

                return CanEdit
                    ? string.Format("🌐 Сервер: {0} (Режим организатора)", server)
                    : string.Format("🌐 Сервер: {0} (Режим просмотра)", server);
            }
        }

        public ICommand UnlockOrganizerCommand { get; private set; }
        public ICommand LockOrganizerCommand { get; private set; }
        public ICommand SyncRemoteCommand { get; private set; }
        public ICommand DisconnectRemoteCommand { get; private set; }

        
        /// Коллекция команд для UI (ListView/DataGrid). Observable для добавления/удаления.
        
        public ObservableCollection<Team> Teams { get; } = new ObservableCollection<Team>();

        // Расписание
        
        /// Коллекция матчей (генерируется стратегией, обновляется из сохранённых).
        
        // Расписание теперь в ScheduleVM
        // public ObservableCollection<Match> Schedule { get; } = new ObservableCollection<Match>();

        public TournamentStatistics Statistics { get; private set; } = new TournamentStatistics();

        private TournamentBracket _bracket;
        /// <summary>
        /// Олимпийская сетка турнира.
        /// </summary>
        public TournamentBracket Bracket
        {
            get => _bracket;
            private set
            {
                _bracket = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsOlympic));
            }
        }

        /// <summary>
        /// Флаг, является ли турнир олимпийским (для отображения вкладки Сетка).
        /// </summary>
        public bool IsOlympic => CurrentTournament?.Type == "Олимпийский";

        private string _scheduleMessage;
        
        /// Сообщение о статусе расписания (для TextBlock в UI).
        
        public string ScheduleMessage
        {
            get => _scheduleMessage;
            private set
            {
                if (_scheduleMessage != value)
                {
                    _scheduleMessage = value;
                    OnPropertyChanged();
                }
            }
        }

        // Результаты (полиморфные)
        // Вся логика отображения теперь внутри ResultsData и DataTemplate
        
        private ResultsData _currentResults;
        public ResultsData CurrentResults
        {
            get => _currentResults;
            private set
            {
                if (_currentResults != value)
                {
                    _currentResults = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(LeaderText)); // Лидер зависит от результатов
                }
            }
        }

        /// <summary>
        /// Флаг, является ли турнир швейцарским.
        /// </summary>
        public bool IsSwiss => CurrentTournament?.Type == "Швейцарский";

        /// <summary>
        /// Флаг, сгенерирован ли первый тур (начался ли турнир).
        /// </summary>
        public bool IsFirstRoundGenerated => CurrentTournament?.Matches != null && CurrentTournament.Matches.Any(m => m.Round == 1);

        public int TotalRounds
        {
            get => CurrentTournament?.TotalRounds ?? 0;
            set
            {
                if (CurrentTournament != null && CurrentTournament.TotalRounds != value)
                {
                    // Проверка на уменьшение после начала
                    if (IsFirstRoundGenerated && value < CurrentTournament.TotalRounds)
                    {
                        MessageBox.Show("Нельзя уменьшать количество туров после начала турнира.", "Предупреждение", MessageBoxButton.OK, MessageBoxImage.Warning);
                        OnPropertyChanged(); // Возвращаем старое значение в UI
                        return;
                    }

                    // Проверка на лимит увеличения после начала (+1 или +2)
                    if (IsFirstRoundGenerated)
                    {
                        // Здесь нужна логика: сколько было изначально?
                        // Но если мы разрешаем только увеличивать, то CurrentTournament.TotalRounds 
                        // всегда будет расти. Пользователь просил "добавить еще 1-2 тура максимум".
                        // Будем считать от текущего значения при загрузке? 
                        // Для простоты: не даем прыгать больше чем на 2 за раз.
                        if (value > CurrentTournament.TotalRounds + 2)
                        {
                            MessageBox.Show("За один раз можно добавить не более 2 туров.", "Ограничение", MessageBoxButton.OK, MessageBoxImage.Information);
                            OnPropertyChanged();
                            return;
                        }
                    }

                    CurrentTournament.TotalRounds = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(RecommendedRoundsHint));
                }
            }
        }

        public string RecommendedRoundsHint
        {
            get
            {
                if (!IsSwiss) return null;
                var (min, max, rec, _) = GetSwissRoundsLimits(TeamsCount);
                return $"Рекомендуется {rec} туров для {TeamsCount} команд.\nМинимум: {min} | Максимум: {max}";
            }
        }

        public ICommand ApplyRecommendedRoundsCommand { get; private set; }

        private (int min, int max, int recMin, int recMax) GetSwissRoundsLimits(int teamCount)
        {
            int min;
            if (teamCount <= 6) min = 4;
            else if (teamCount <= 10) min = 5;
            else if (teamCount <= 16) min = 6;
            else if (teamCount <= 24) min = 7;
            else if (teamCount <= 32) min = 8;
            else min = (int)Math.Ceiling(Math.Log(teamCount, 2)) + 3; // Экстраполяция

            int rec = min + 1;
            int max = min + 2;

            return (min, max, rec, rec);
        }

        // Вычисляемые свойства для UI
        
        public int TeamsCount => Teams.Count;

        public bool HasContacts => !string.IsNullOrWhiteSpace(CurrentTournament?.Contacts);

        
        /// Формат турнира (для заголовка).
        
        public string FormatText => CurrentTournament?.Type ?? "";

        
        /// Даты турнира с форматированием.
        
        public string DatesText
        {
            get
            {
                if (CurrentTournament == null) return "";
                string start = CurrentTournament.StartDate.ToString("d MMMM yyyy");
                if (CurrentTournament.EndDate.HasValue)
                {
                    string end = CurrentTournament.EndDate.Value.ToString("d MMMM yyyy");
                    return $"{start} – {end}";
                }
                return $"{start}\nтурнир продолжается";
            }
        }

        /// Текст статуса турнира.
        public string TournamentStatusText
        {
            get
            {
                if (CurrentTournament == null) return "—";

                // Если статус явно задан в модели
                if (!string.IsNullOrWhiteSpace(CurrentTournament.Status))
                {
                    // Делаем первую букву заглавной для красоты
                    return char.ToUpper(CurrentTournament.Status[0]) + CurrentTournament.Status.Substring(1).ToLower();
                }

                // Авто-определение
                var now = DateTime.Now.Date;
                if (now < CurrentTournament.StartDate.Date) return "Не начат";
                if (CurrentTournament.EndDate.HasValue && now > CurrentTournament.EndDate.Value.Date) return "Завершён";
                
                return "Идёт";
            }
        }

        /// Текст прогресса матчей ("X из Y").
        public string MatchesProgressText
        {
            get
            {
                int played = ScheduleVM?.Played ?? 0;
                int total = ScheduleVM?.TotalMatches ?? 0;
                return $"{played} из {total}";
            }
        }

        /// Текст текущего лидера.
        public string LeaderText
        {
            get
            {
                if (CurrentResults is RoundRobinResultsData rrData && rrData.Rows.Count > 0)
                {
                    // Ищем первое место
                    var leader = rrData.Rows.FirstOrDefault(r => r.Place == 1);
                    if (leader == null) return "Лидер: —";

                    return $"Лидер: {leader.TeamName} — {leader.Points} очков";
                }
                return "Лидер: —";
            }
        }

        /// Команда завершения турнира.
        public ICommand FinishTournamentCommand { get; private set; }


        /// Флаг live-режима (для индикатора в UI).

        public bool IsLive => CurrentTournament?.IsLive ?? false;

        // Статистика
        
        /// Сыгранные матчи.
        
        public int TotalMatchesPlayed => ScheduleVM?.Matches.Count(m => !string.IsNullOrWhiteSpace(m.Status) &&
            (string.Equals(m.Status, "Сыгран", StringComparison.OrdinalIgnoreCase) || 
             string.Equals(m.Status, "Техническое поражение", StringComparison.OrdinalIgnoreCase))) ?? 0;

        
        /// Всего сыгранных сетов (партий).
        
        public int TotalSetsPlayed
        {
            get
            {
                int total = 0;
                foreach (var match in ScheduleVM?.Matches ?? Enumerable.Empty<Match>())
                {
                    if (!string.IsNullOrWhiteSpace(match.SetsBySet))
                    {
                        var sets = match.SetsBySet.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
                        total += sets.Length;
                    }
                }
                return total;
            }
        }

        
        /// Всего набранных очков (мячей).
        
        public int TotalPointsScored
        {
            get
            {
                int total = 0;
                foreach (var match in ScheduleVM?.Matches ?? Enumerable.Empty<Match>())
                {
                    if (!string.IsNullOrWhiteSpace(match.TotalScore))
                    {
                        var parts = match.TotalScore.Split(':');
                        if (parts.Length == 2)
                        {
                            if (int.TryParse(parts[0].Trim(), out int p1) &&
                                int.TryParse(parts[1].Trim(), out int p2))
                            {
                                total += p1 + p2;
                            }
                        }
                    }
                }
                return total;
            }
        }

        
        /// Самый ценный игрок (по количеству MVP в матчах).
        
        public string MostValuablePlayerName
        {
            get
            {
                var mvpCounts = ScheduleVM?.Matches
                    .Where(m => !string.IsNullOrWhiteSpace(m.Mvp))
                    .GroupBy(m => m.Mvp)
                    .OrderByDescending(g => g.Count())
                    .FirstOrDefault();
                return mvpCounts?.Key ?? "—";
            }
        }


        /// Команда MVP.

        public string MostValuablePlayerTeam
        {
            get
            {
                var mvp = MostValuablePlayerName;
                if (mvp == "—") return "—";

                var team = Teams.FirstOrDefault(t =>
                    t.Players != null && t.Players.Any(p =>
                        string.Equals(p.Name, mvp, StringComparison.OrdinalIgnoreCase)));
                return team?.Name ?? "—";
            }
        }

        /// Количество MVP у самого ценного игрока.

        public int MostValuablePlayerCount
        {
            get
            {
                var mvp = MostValuablePlayerName;
                if (mvp == "—") return 0;

                return ScheduleVM?.Matches
                    .Count(m => string.Equals(m.Mvp, mvp, StringComparison.OrdinalIgnoreCase)) ?? 0;
            }
        }

        
        /// Лидер по победам.
        
        public string MostPopularTeamName
        {
            get
            {
                var wins = new Dictionary<string, int>();
                foreach (var match in ScheduleVM?.Matches ?? Enumerable.Empty<Match>())
                {
                    if (string.IsNullOrWhiteSpace(match.Status) ||
                        (!string.Equals(match.Status, "Сыгран", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(match.Status, "Техническое поражение", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var outcome = GetOutcome(match);
                    if (outcome == 1d)
                    {
                        int currentWins;
                        wins.TryGetValue(match.Team1, out currentWins);
                        wins[match.Team1] = currentWins + 1;
                    }
                    else if (outcome == 0d)
                    {
                        int currentWins;
                        wins.TryGetValue(match.Team2, out currentWins);
                        wins[match.Team2] = currentWins + 1;
                    }
                }

                var topTeam = wins.OrderByDescending(kvp => kvp.Value).FirstOrDefault();
                return topTeam.Key ?? "—";
            }
        }

        
        /// Победы лидера.
        
        public int MostPopularTeamWins
        {
            get
            {
                var teamName = MostPopularTeamName;
                if (teamName == "—") return 0;

                int wins = 0;
                foreach (var match in ScheduleVM?.Matches ?? Enumerable.Empty<Match>())
                {
                    if (string.IsNullOrWhiteSpace(match.Status) ||
                        (!string.Equals(match.Status, "Сыгран", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(match.Status, "Техническое поражение", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    var outcome = GetOutcome(match);
                    if ((outcome == 1d && match.Team1 == teamName) ||
                        (outcome == 0d && match.Team2 == teamName))
                        wins++;
                }
                return wins;
            }
        }

        
        /// Сыгранные матчи лидера.
        
        public int MostPopularTeamMatchesPlayed
        {
            get
            {
                var teamName = MostPopularTeamName;
                if (teamName == "—") return 0;

                int played = 0;
                foreach (var match in ScheduleVM?.Matches ?? Enumerable.Empty<Match>())
                {
                    if (string.IsNullOrWhiteSpace(match.Status) ||
                        (!string.Equals(match.Status, "Сыгран", StringComparison.OrdinalIgnoreCase) &&
                         !string.Equals(match.Status, "Техническое поражение", StringComparison.OrdinalIgnoreCase)))
                        continue;

                    if (match.Team1 == teamName || match.Team2 == teamName)
                        played++;
                }
                return played;
            }
        }

        
        /// Процент побед лидера.
        
        public double MostPopularTeamWinPercentage
        {
            get
            {
                var teamName = MostPopularTeamName;
                if (teamName == "—") return 0;

                int played = MostPopularTeamMatchesPlayed;
                if (played == 0) return 0;

                int wins = MostPopularTeamWins;
                return Math.Round((double)wins / played * 100, 1);
            }
        }

        // Команды
        
        /// Команда добавления команды (кнопка).
        
        public ICommand AddTeamCommand { get; }

        
        /// Команда редактирования команды (по параметру Team).
        
        public ICommand EditTeamCommand { get; }

        
        /// Команда открытия карточки матча.

        public ICommand OpenMatchCommand { get; }

        /// Команда открытия графической карточки матча для экспорта.
        public ICommand OpenMatchGraphicCardCommand { get; }

        /// Команда экспорта результатов.
        public ICommand ExportResultsCommand { get; }

        /// Команда экспорта результатов в Excel.
        public ICommand ExportResultsExcelCommand { get; }

        /// Команда импорта команд из Excel.
        public ICommand ImportTeamsExcelCommand { get; }

        /// Команда экспорта команд в Excel.
        public ICommand ExportTeamsExcelCommand { get; }

        /// Команда скачивания шаблона для импорта команд.
        public ICommand DownloadTemplateCommand { get; }

        /// <summary>
        /// Команда экспорта всех данных текущего турнира в JSON-файл (для сайта).
        /// </summary>
        public ICommand ExportTournamentJsonCommand { get; }

        // Settings Tab Properties and Commands
        
        public List<string> AvailableAccessModes { get; } = new List<string> { "Доступно всем", "Приватный" };

        public string SelectedAccessMode
        {
            get => (CurrentTournament?.IsPublic ?? true) ? "Доступно всем" : "Приватный";
            set
            {
                if (CurrentTournament != null)
                {
                    CurrentTournament.IsPublic = value != "Приватный";
                    OnPropertyChanged();
                }
            }
        }

        /// Доступные города для выбора места проведения.
        
        public ObservableCollection<string> AvailableCities { get; } = new ObservableCollection<string>();

        /// Доступные стратегии расписания.
        
        public List<string> AvailableScheduleStrategies { get; private set; } = new List<string>();

        /// Доступные типы турниров.
        
        public List<string> AvailableTournamentTypes { get; } = new List<string> { "Круговой", "Плей-офф", "Швейцарка", GroupPlayoffFormat.Type };

        /// Доступные виды спорта.
        
        public List<string> AvailableSportTypes { get; } = new List<string> { "Волейбол", "Футбол", "Баскетбол" };
        
        public List<string> AvailableScoringSystems
        {
            get
            {
                if (CurrentTournament == null) return new List<string>();

                if (string.Equals(CurrentTournament.SportType, "Футбол", StringComparison.OrdinalIgnoreCase))
                {
                    return new List<string> { "Футбол", "Пользовательская" };
                }
                if (string.Equals(CurrentTournament.SportType, "Баскетбол", StringComparison.OrdinalIgnoreCase))
                {
                    return new List<string> { "Баскетбол", "Пользовательская" };
                }
                
                // Волейбол или другое
                return new List<string> { "Итальянская", "FIVB", "Пользовательская" };
            }
        }

        private string _scoringDescription;
        public string ScoringDescription
        {
            get => _scoringDescription;
            set
            {
                if (_scoringDescription != value)
                {
                    _scoringDescription = value;
                    OnPropertyChanged();
                }
            }
        }

        public bool IsCustomScoring => CurrentTournament?.ScoringSystem == "Пользовательская";
        public bool IsGroupPlayoff => GroupPlayoffFormat.AppliesTo(CurrentTournament);
        public bool CanDrawGroups => IsGroupPlayoff && CanEdit && GroupPlayoffFormat.CanEditMatches(CurrentTournament);
        public bool HasUndrawnTeams => CurrentTournament?.Bracket?.GroupStage is GroupStagePlan plan &&
            CurrentTournament.Teams.Any(t => !t.IsBye && !plan.Groups.Any(g => g.Contains(t.Id)));
        public string DrawGroupCount { get; set; }
        public string DrawQualifiers { get; set; }
        public string DrawClassificationRanks { get; set; }
        public bool DrawBronze { get; set; }
        public ICommand DrawGroupsCommand { get; }
        public ICommand AddUndrawnTeamsCommand { get; }

        public string SelectedScoringSystem
        {
            get => CurrentTournament?.ScoringSystem ?? "Итальянская";
            set
            {
                if (CurrentTournament != null && CurrentTournament.ScoringSystem != value)
                {
                    CurrentTournament.ScoringSystem = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(IsCustomScoring));
                    UpdateScoringDescription();
                }
            }
        }

        public int LossPoints
        {
            get => CurrentTournament?.CustomLossPoints ?? 0;
            set
            {
                if (CurrentTournament != null && CurrentTournament.CustomLossPoints != value)
                {
                    CurrentTournament.CustomLossPoints = value;
                    OnPropertyChanged();
                }
            }
        }
        
        public int WinPoints
        {
            get => CurrentTournament?.CustomWinPoints ?? 0;
            set
            {
                if (CurrentTournament != null && CurrentTournament.CustomWinPoints != value)
                {
                    CurrentTournament.CustomWinPoints = value;
                    OnPropertyChanged();
                }
            }
        }

        public int DrawPoints
        {
            get => CurrentTournament?.CustomDrawPoints ?? 0;
            set
            {
                if (CurrentTournament != null && CurrentTournament.CustomDrawPoints != value)
                {
                    CurrentTournament.CustomDrawPoints = value;
                    OnPropertyChanged();
                }
            }
        }

        public List<string> AvailableTieBreakerRules { get; } = new List<string> { "Стандарт", "Футбол", "Баскетбол" };

        public string SelectedTieBreakerRule
        {
            get => CurrentTournament?.TieBreakerRule ?? "Стандарт";
            set
            {
                if (CurrentTournament != null && CurrentTournament.TieBreakerRule != value)
                {
                    CurrentTournament.TieBreakerRule = value;
                    OnPropertyChanged();
                    UpdateScoringDescription();
                }
            }
        }

        /// Команда сохранения настроек.
        
        public ICommand SaveSettingsCommand { get; private set; }

        /// Команда отмены изменений настроек.
        
        public ICommand CancelSettingsCommand { get; private set; }

        /// Команда удаления турнира.
        
        public ICommand DeleteTournamentCommand { get; private set; }

        /// Команда пересчета расписания.
        
        public ICommand RegenerateScheduleCommand { get; private set; }


        /// Конструктор: загружает турнир по ID, инициализирует коллекции, команды, генерирует расписание/результаты, подписывается на изменения.

        /// <param name="tournamentId">ID турнира из списка.</param>
        /// <param name="storage">Сервис хранения.</param>
        /// <param name="scheduleFactory">Фабрика стратегий расписания.</param>
        /// <param name="resultsFactory">Фабрика провайдеров результатов.</param>
        /// <param name="statisticsFactory">Фабрика калькуляторов статистики.</param>
        public TournamentViewModel(
            Guid tournamentId,
            IStorage storage,
            IScheduleStrategyFactory scheduleFactory,
            IResultsProviderFactory resultsFactory,
            IStatisticsCalculatorFactory statisticsFactory,
            IImageEncoderStrategyFactory imageEncoderFactory,
            IMatchService matchService,
            IExcelService excelService,
            ITournamentJsonExportService jsonExportService = null,
            Tournament loadedTournament = null,
            bool? loadedCanEdit = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _operations = new TournamentOperationsService(_storage);
            _scheduleFactory = scheduleFactory ?? throw new ArgumentNullException(nameof(scheduleFactory));
            _resultsFactory = resultsFactory ?? throw new ArgumentNullException(nameof(resultsFactory));
            _statisticsFactory = statisticsFactory ?? throw new ArgumentNullException(nameof(statisticsFactory));
            _imageEncoderFactory = imageEncoderFactory ?? throw new ArgumentNullException(nameof(imageEncoderFactory));
            _matchService = matchService ?? throw new ArgumentNullException(nameof(matchService));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _jsonExportService = jsonExportService ?? new TournamentJsonExportService();

            CurrentTournament = loadedTournament ?? _storage.GetTournamentById(tournamentId);

            // Если турнир не найден (например, при Guid.Empty), создаем новый
            if (CurrentTournament == null && tournamentId != Guid.Empty)
            {
                throw new ArgumentException($"Турнир с ID {tournamentId} не найден.");
            }
            else if (CurrentTournament == null && tournamentId == Guid.Empty)
            {
                // Для отладки - если передан пустой GUID, создаем временный турнир
                CurrentTournament = new Tournament
                {
                    Id = Guid.NewGuid(),
                    Name = "Новый турнир",
                    Type = "Круговой",
                    SportType = "Волейбол"
                };
            }

            CanEdit = loadedCanEdit ?? _storage.IsTournamentEditable(CurrentTournament);
            DrawGroupsCommand = new RelayCommand(_ => DrawGroups());
            AddUndrawnTeamsCommand = new RelayCommand(_ => UpdateGroups(() => _operations.AddUndrawnTeams(CurrentTournament)));

            if (CurrentTournament != null && CurrentTournament.Teams != null)
            {
                foreach (var team in CurrentTournament.Teams)
                {
                    Teams.Add(team);
                }
            }

            RecreateScheduleVM();

            // Загружаем сетку, если она есть
            Bracket = CurrentTournament.Bracket;
            if (CurrentTournament.Type == "Олимпийский")
            {
                if (Bracket == null && Teams.Count >= 2 && CanEdit)
                {
                    RegenerateBracket();
                }
                else if (Bracket != null)
                {
                    Bracket.ReconnectReferences();
                    SubscribeToBracket(Bracket);
                    if (CanEdit)
                    {
                        _operations.Save(CurrentTournament);
                    }
                }

                ScheduleVM.LoadMatches();
            }

            AddTeamCommand = new RelayCommand(OpenAddTeamWindow);
            EditTeamCommand = new RelayCommand(EditTeam, t => t is Team);
            OpenMatchCommand = new RelayCommand(OpenMatchCard, m => m is Match);
            OpenMatchGraphicCardCommand = new RelayCommand(OpenMatchGraphicCard, m => m is Match);
            ExportResultsCommand = new RelayCommand(OpenExportWindow);
            ExportResultsExcelCommand = new RelayCommand(ExportResultsExcel);
            ImportTeamsExcelCommand = new RelayCommand(ImportTeamsExcel);
            ExportTeamsExcelCommand = new RelayCommand(ExportTeamsExcel);
            DownloadTemplateCommand = new RelayCommand(DownloadTemplate);
            ExportTournamentJsonCommand = new RelayCommand(ExportTournamentJson);
            ApplyRecommendedRoundsCommand = new RelayCommand(_ => 
            {
                var limits = GetSwissRoundsLimits(TeamsCount);
                TotalRounds = limits.recMin; // Берем нижнюю границу рекомендации
            });

            UnlockOrganizerCommand = new RelayCommand(UnlockOrganizer);
            LockOrganizerCommand = new RelayCommand(LockOrganizer);
            SyncRemoteCommand = new RelayCommand(SyncRemoteTournament);
            DisconnectRemoteCommand = new RelayCommand(DisconnectRemoteTournament);

            SelectSelfCellImageCommand = new RelayCommand(SelectSelfCellImage);
            SetPresetSelfCellImageCommand = new RelayCommand(SetPresetSelfCellImage);
            ClearSelfCellImageCommand = new RelayCommand(_ => ApplySelfCellImageData(string.Empty));
            OnSelfCellClickCommand = new RelayCommand(OnSelfCellClick);

            // GenerateSchedule(); // Теперь в ScheduleVM
            GenerateResults();

            // Events are already attached inside RecreateScheduleVM

            UpdateResultsFromMatches();
            UpdateStatistics();
            
            // Инициализация команд Settings
            SaveSettingsCommand = new RelayCommand(SaveSettings);
            CancelSettingsCommand = new RelayCommand(CancelSettings);
            DeleteTournamentCommand = new RelayCommand(DeleteTournament);
            RegenerateScheduleCommand = new RelayCommand(param => 
            {
                if (IsOlympic) RegenerateBracket();
                else ScheduleVM.RefreshCommand.Execute(null);
            });
            
            // Загрузка данных для Settings
            LoadCities();
            LoadScheduleStrategies();
            UpdateScoringDescription();
            
            // Инициализация команды завершения
            FinishTournamentCommand = new RelayCommand(FinishTournament, CanFinishTournament);
        }

        private const int MinSelfImagePixels = 16;
        private const int MaxSelfImagePixels = 512;
        private const int MaxNormalizedCellImagePixels = 64;

        private void OnSelfCellClick(object parameter)
        {
            if (!CanEdit) return;
            var cell = parameter as CellResult;
            if (cell != null && !cell.IsSelf) return;
            SelectSelfCellImage(null);
        }

        private void SelectSelfCellImage(object parameter)
        {
            if (!CanEdit || CurrentTournament == null) return;

            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Title = "Выберите изображение для серой ячейки (от 16x16 до 512x512 пикс.)",
                Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|Все файлы (*.*)|*.*"
            };

            if (ofd.ShowDialog() == true)
            {
                try
                {
                    byte[] rawBytes = System.IO.File.ReadAllBytes(ofd.FileName);
                    int width;
                    int height;
                    byte[] normalizedPngBytes;

                    using (var ms = new System.IO.MemoryStream(rawBytes))
                    {
                        var bmp = new System.Windows.Media.Imaging.BitmapImage();
                        bmp.BeginInit();
                        bmp.CacheOption = System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
                        bmp.StreamSource = ms;
                        bmp.EndInit();
                        bmp.Freeze();

                        width = bmp.PixelWidth;
                        height = bmp.PixelHeight;

                        if (width < MinSelfImagePixels || height < MinSelfImagePixels ||
                            width > MaxSelfImagePixels || height > MaxSelfImagePixels)
                        {
                            MessageBox.Show(
                                string.Format(
                                    "Размер выбранного изображения ({0}×{1} пикс.) не соответствует ограничениям.\n\n" +
                                    "Допустимый размер: от {2}×{2} до {3}×{3} пикселей.\n" +
                                    "Пожалуйста, выберите изображение подходящего размера.",
                                    width, height, MinSelfImagePixels, MaxSelfImagePixels),
                                "Ограничение размера изображения",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                            return;
                        }

                        // Масштабируем и перекодируем в PNG с фиксированным размером <= 64x64 пикс.,
                        // чтобы изображение гарантированно и чётко вставало в ячейку 57x60 независимо от DPI файла
                        double scale = 1.0;
                        if (width > MaxNormalizedCellImagePixels || height > MaxNormalizedCellImagePixels)
                        {
                            scale = Math.Min(
                                (double)MaxNormalizedCellImagePixels / width,
                                (double)MaxNormalizedCellImagePixels / height);
                        }

                        System.Windows.Media.Imaging.BitmapSource sourceToEncode = bmp;
                        if (scale < 1.0)
                        {
                            var transformed = new System.Windows.Media.Imaging.TransformedBitmap(
                                bmp,
                                new System.Windows.Media.ScaleTransform(scale, scale));
                            transformed.Freeze();
                            sourceToEncode = transformed;
                        }

                        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(sourceToEncode));
                        using (var outMs = new System.IO.MemoryStream())
                        {
                            encoder.Save(outMs);
                            normalizedPngBytes = outMs.ToArray();
                        }
                    }

                    string base64Data = "base64:" + Convert.ToBase64String(normalizedPngBytes);
                    ApplySelfCellImageData(base64Data);
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show(
                        string.Format("Не удалось загрузить изображение (убедитесь, что файл является корректной картинкой PNG/JPG/BMP): {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)),
                        "Ошибка загрузки изображения",
                        MessageBoxButton.OK,
                        MessageBoxImage.Error);
                }
            }
        }

        private void SetPresetSelfCellImage(object parameter)
        {
            if (!CanEdit || CurrentTournament == null) return;
            string preset = parameter as string;
            if (preset == null) return;
            ApplySelfCellImageData(preset);
        }

        private void ApplySelfCellImageData(string imageData)
        {
            if (CurrentTournament == null) return;

            CurrentTournament.LogoUrl = imageData ?? string.Empty;

            if (CurrentResults is RoundRobinResultsData rrData && rrData.Rows != null)
            {
                foreach (var row in rrData.Rows)
                {
                    if (row.Cells == null) continue;
                    foreach (var cell in row.Cells)
                    {
                        if (cell != null && cell.IsSelf)
                        {
                            cell.SelfImageData = CurrentTournament.LogoUrl;
                        }
                    }
                }
            }

            if (CanEdit)
            {
                _operations.Save(CurrentTournament);
            }

            OnPropertyChanged(nameof(HasSelfCellImage));
            OnPropertyChanged(nameof(SelfCellImageData));
            OnPropertyChanged(nameof(SelfCellImageStatusText));
        }

        private void UnlockOrganizer(object parameter)
        {
            if (CurrentTournament == null || !CurrentTournament.IsRemote) return;

            if (CurrentTournament.IsOfflineCache)
            {
                MessageBox.Show(
                    "Редактирование удалённого турнира недоступно в оффлайн-режиме.\nВосстановите подключение к серверу и нажмите «Обновить с сервера».",
                    "Оффлайн-режим",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
                return;
            }

            var currentWindow = Application.Current.Windows
                .OfType<TournamentWindow>()
                .FirstOrDefault(w => w.IsActive);

            var loginWindow = new OrganizerLoginWindow(CurrentTournament, _storage)
            {
                Owner = currentWindow
            };

            if (loginWindow.ShowDialog() == true)
            {
                CanEdit = _storage.IsTournamentEditable(CurrentTournament);
                NotifyStorageStateChanged();
            }
        }

        private void LockOrganizer(object parameter)
        {
            if (CurrentTournament == null || !CurrentTournament.IsRemote) return;
            _storage.LockTournament(CurrentTournament);
            CanEdit = _storage.IsTournamentEditable(CurrentTournament);
            NotifyStorageStateChanged();
        }

        private void SyncRemoteTournament(object parameter)
        {
            if (CurrentTournament == null || !CurrentTournament.IsRemote) return;

            bool ok = _storage.TrySyncRemoteTournament(CurrentTournament.Id, out Tournament synced);
            if (synced != null)
            {
                CurrentTournament = synced;
                CanEdit = _storage.IsTournamentEditable(CurrentTournament);

                Teams.Clear();
                if (CurrentTournament.Teams != null)
                {
                    foreach (var team in CurrentTournament.Teams)
                    {
                        Teams.Add(team);
                    }
                }

                Bracket = CurrentTournament.Bracket;
                if (Bracket != null)
                {
                    Bracket.ReconnectReferences();
                    SubscribeToBracket(Bracket);
                }

                RecreateScheduleVM();
                GenerateResults();
                UpdateStatistics();
                NotifyStorageStateChanged();
            }

            if (ok)
            {
                MessageBox.Show("Данные турнира успешно синхронизированы с сервером!", "Синхронизация", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                MessageBox.Show(
                    "Сервер сейчас недоступен. Вы просматриваете сохранённую локальную оффлайн-копию турнира.",
                    "Оффлайн-режим",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }

        private void DisconnectRemoteTournament(object parameter)
        {
            if (CurrentTournament == null || !CurrentTournament.IsRemote) return;

            var res = MessageBox.Show(
                string.Format("Отключить турнир «{0}» от списка на этом ПК?\n\nНа удалённом сервере турнир останется нетронутым, и вы сможете подключить его снова в любой момент.", CurrentTournament.Name),
                "Отключение удалённого турнира",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);

            if (res == MessageBoxResult.Yes)
            {
                _storage.DisconnectLocalCopy(CurrentTournament.Id);
                Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.DataContext == this)?.Close();
            }
        }

        private void NotifyStorageStateChanged()
        {
            OnPropertyChanged(nameof(CurrentTournament));
            OnPropertyChanged(nameof(IsRemote));
            OnPropertyChanged(nameof(IsOfflineCache));
            OnPropertyChanged(nameof(ShowUnlockOrganizerButton));
            OnPropertyChanged(nameof(ShowLockOrganizerButton));
            OnPropertyChanged(nameof(StorageStatusText));
            OnPropertyChanged(nameof(TeamsCount));
            OnPropertyChanged(nameof(FormatText));
            OnPropertyChanged(nameof(DatesText));
            OnPropertyChanged(nameof(TournamentStatusText));
            OnPropertyChanged(nameof(IsRoundRobin));
            OnPropertyChanged(nameof(CanEditRoundRobin));
            OnPropertyChanged(nameof(HasSelfCellImage));
            OnPropertyChanged(nameof(SelfCellImageData));
            OnPropertyChanged(nameof(SelfCellImageStatusText));
        }

        private void FinishTournament(object parameter)
        {
            if (MessageBox.Show("Вы уверены, что хотите завершить турнир? Это действие установит статус 'Завершён' и дату окончания на сегодня.", 
                "Завершение турнира", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                if (CurrentTournament != null)
                {
                    _operations.Finish(CurrentTournament, DateTime.Now);

                    OnPropertyChanged(nameof(TournamentStatusText));
                    OnPropertyChanged(nameof(DatesText));
                    OnPropertyChanged(nameof(IsLive)); // Обновит индикатор Live
                    OnPropertyChanged(nameof(CanDrawGroups));
                    
                    // Обновить состояние команды (кнопка станет неактивной)
                    (FinishTournamentCommand as RelayCommand)?.RaiseCanExecuteChanged();
                }
            }
        }

        private bool CanFinishTournament(object parameter)
        {
            // Можно завершить, если статус не "Завершён" и все матчи сыграны
            if (CurrentTournament == null) return false;
            
            bool isFinished = string.Equals(CurrentTournament.Status, "Завершён", StringComparison.OrdinalIgnoreCase);
            if (isFinished) return false;

            if (GroupPlayoffFormat.AppliesTo(CurrentTournament))
                return CanEdit && GroupPlayoffFormat.IsComplete(CurrentTournament);

            // Проверяем, что есть матчи и все они сыграны
            if (ScheduleVM == null || ScheduleVM.TotalMatches == 0) return false;
            
            return ScheduleVM.Played == ScheduleVM.TotalMatches;
        }

        private void OnScheduleViewModelPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(ScheduleViewModel.Played) || 
                e.PropertyName == nameof(ScheduleViewModel.TotalMatches))
            {
                OnPropertyChanged(nameof(MatchesProgressText));
                (FinishTournamentCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        private void OpenAddTeamWindow(object parameter)
        {
            if (!CanEdit) return;

            var currentWindow = Application.Current.Windows
                .OfType<TournamentWindow>()
                .FirstOrDefault(w => w.IsActive);
            if (currentWindow != null)
            {
                var addTeamWindow = new AddTeamWindow(currentWindow, CurrentTournament.Id);
                if (addTeamWindow.ShowDialog() == true)
                {
                    var updated = _storage.GetTournamentById(CurrentTournament.Id);
                    if (updated != null)
                    {
                        CurrentTournament = updated;
                        OnPropertyChanged(nameof(CurrentTournament));
                        OnPropertyChanged(nameof(IsOlympic));
                        OnPropertyChanged(nameof(IsSwiss));
                        
                        RecreateScheduleVM();
                        
                        Teams.Clear();
                        foreach (var team in updated.Teams)
                        {
                            Teams.Add(team);
                        }
                        RegenerateBracket();
                    }
                    OnPropertyChanged(nameof(TeamsCount));
 
                    ScheduleVM.LoadMatches();
                    GenerateResults();
                    UpdateStatistics();
                }
            }
        }

        private void OpenExportWindow(object parameter)
        {
            var currentWindow = Application.Current.Windows
                .OfType<TournamentWindow>()
                .FirstOrDefault(w => w.IsActive);

            if (currentWindow != null && CurrentTournament != null && CurrentResults != null)
            {
                var exportViewModel = new ExportPreviewViewModel(
                    CurrentTournament.Name,
                    CurrentResults is OlympicBracketResultsData ? "Плей-офф" : "Результаты",
                    CurrentResults is MultiStageResultsData mixed ? mixed.ForPreview() : CurrentResults,
                    _imageEncoderFactory);

                var exportWindow = new View.ExportPreviewWindow(currentWindow, exportViewModel);
                exportWindow.ShowDialog();
            }
            else
            {
                MessageBox.Show("Нет результатов для экспорта.", "Информация", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void EditTeam(object parameter)
        {
            var team = parameter as Team;
            if (team == null) return;

            if (!CanEdit)
            {
                string playersInfo = team.Players != null && team.Players.Any()
                    ? string.Join("\n", team.Players.Select((p, idx) => string.Format("{0}. {1}{2}", idx + 1, p.Name, p.IsCaptain ? " (Капитан)" : "")))
                    : "Список игроков не указан";

                MessageBox.Show(
                    string.Format("Команда: {0}\nКапитан: {1}\n\nСостав команды:\n{2}",
                        team.Name,
                        string.IsNullOrWhiteSpace(team.Captain) ? "—" : team.Captain,
                        playersInfo),
                    "Информация о команде",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                return;
            }

            var currentWindow = Application.Current.Windows
                .OfType<TournamentWindow>()
                .FirstOrDefault(w => w.IsActive);
            if (currentWindow != null)
            {
                var editTeamWindow = new AddTeamWindow(currentWindow, CurrentTournament.Id, team);
                if (editTeamWindow.ShowDialog() == true)
                {
                    var updated = _storage.GetTournamentById(CurrentTournament.Id);
                    if (updated != null)
                    {
                        CurrentTournament = updated;
                        OnPropertyChanged(nameof(CurrentTournament));
                        OnPropertyChanged(nameof(IsOlympic));
                        OnPropertyChanged(nameof(IsSwiss));

                        RecreateScheduleVM();

                        Teams.Clear();
                        foreach (var t in updated.Teams)
                        {
                            Teams.Add(t);
                        }
                        Bracket = updated.Bracket;
                        SubscribeToBracket(Bracket);
                    }
                    OnPropertyChanged(nameof(TeamsCount));
 
                    ScheduleVM.LoadMatches();
                    GenerateResults();
                    UpdateStatistics();
                }
            }
        }

        /// Инициализирует структуру таблицы результатов (очищает коллекции, проверяет базовые условия).
        /// Публичный метод для принудительного обновления результатов (для внешнего вызова из UI).
        public void RefreshResults()
        {
            GenerateResults();
        }

        /// Вызывается один раз при загрузке турнира или при изменении команд/формата.
        /// После инициализации сразу запускает полный расчёт через калькулятор.
        /// Вызывается один раз при загрузке турнира или при изменении команд/формата.
        /// После инициализации сразу запускает полный расчёт через калькулятор.
        private void GenerateResults()
        {
            // Базовые проверки — если не прошли, калькулятор не вызываем
            if (CurrentTournament == null) return;
            
            // Просто запускаем полный расчёт
            UpdateResultsFromMatches();
        }


        /// Полный пересчёт таблицы результатов и статистики с использованием калькулятора по виду спорта.
        /// Вызывается при любом изменении матчей, добавлении команд и т.д.
        private void UpdateResultsFromMatches()
        {
            if (CurrentTournament == null)
            {
                CurrentResults = new RoundRobinResultsData { StatusMessage = "Турнир не найден." };
                return;
            }



            // Получаем провайдера через фабрику
            var provider = _resultsFactory.GetProvider(CurrentTournament);
            if (provider == null)
            {
                CurrentResults = new RoundRobinResultsData { StatusMessage = "Провайдер результатов не найден." };
                return;
            }

            // Рассчитываем результаты
            // Если тип результата тот же, что и был, можно было бы оптимизировать (mutating),
            // но пока просто присваиваем новый объект, так как вся логика инкапсулирована в ComputeResults.
            // WPF DataTemplate автоматически обновится.
            var newResults = provider.ComputeResults(CurrentTournament, ScheduleVM.Matches);

            // RoundRobin — мутируем существующий объект для плавного обновления (без моргания DataTemplate)
            if (CurrentResults is RoundRobinResultsData oldRR2 && newResults is RoundRobinResultsData newRR2)
            {
                oldRR2.StatusMessage  = newRR2.StatusMessage;
                oldRR2.LastUpdate     = newRR2.LastUpdate;
                oldRR2.HeaderNumbers  = newRR2.HeaderNumbers;
                oldRR2.Rows.Clear();
                foreach (var r in newRR2.Rows) oldRR2.Rows.Add(r);
                // CurrentResults уже тот же объект — PropertyChanged не нужен
                return;
            }

            // Для всех остальных (Olympic, Swiss и т.д.) — просто подставляем новый объект.
            // OlympicBracketResultsData сам вычислит AllMatches/Connections в сеттере Bracket.
            CurrentResults = newResults;
        }

        private double? GetOutcome(Match match)
        {
            var score = match.Score;
            return score == null ? (double?)null : score.Left > score.Right ? 1d : score.Left < score.Right ? 0d : 0.5d;
        }
        private void UpdateStatistics()
        {
            if (CurrentTournament == null)
            {
                Statistics = new TournamentStatistics { SportType = string.Empty };
            }
            else
            {
                var calculator = _statisticsFactory.GetCalculator(CurrentTournament.SportType);
                
                // Старый калькулятор статистики ожидает IEnumerable<ResultRow>.
                // Если текущие результаты — RoundRobin, передаём Rows.
                // Если нет — передаём пустой список.
                var rows = (CurrentResults as RoundRobinResultsData)?.Rows ?? Enumerable.Empty<ResultRow>();
                
                Statistics = calculator.Calculate(CurrentTournament, ScheduleVM.Matches, rows);
            }

            OnPropertyChanged(nameof(Statistics));
        }

        // Settings Tab Methods

        /// Загружает список городов из CitiesService.
        private void LoadCities()
        {
            var citiesService = new Services.CitiesService();
            var cities = citiesService.LoadCities();
            AvailableCities.Clear();
            foreach (var city in cities)
            {
                AvailableCities.Add(city);
            }
        }

        /// Загружает доступные стратегии расписания из фабрики.
        private void LoadScheduleStrategies()
        {
            // Получаем доступные стратегии из фабрики
            AvailableScheduleStrategies = new List<string>
            {
                "Круговая (Бергер)",
                "Плей-офф (в разработке)",
                "Швейцарка (в разработке)"
            };
        }

        /// Обновляет описание системы очков.
        private void UpdateScoringDescription()
        {
            if (CurrentTournament == null) return;
            var strategy = ScoringStrategyFactory.GetStrategy(CurrentTournament);
            ScoringDescription = strategy.Description;
        }

        /// Сохраняет изменения настроек турнира.
        private void SaveSettings(object parameter)
        {
            if (CurrentTournament == null) return;

            // Валидация
            if (IsCustomScoring)
            {
                if (WinPoints < 0 || DrawPoints < 0 || LossPoints < 0)
                {
                    MessageBox.Show("Очки не могут быть отрицательными.", "Ошибка валидации", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }

            var result = MessageBox.Show(
                "Пересчитать очки и таблицу? Это может занять время. Продолжить?", 
                "Сохранение", 
                MessageBoxButton.YesNo, 
                MessageBoxImage.Question);

            if (result != MessageBoxResult.Yes) return;

            try
            {
                // Сохраняем в хранилище
                if (IsGroupPlayoff) _operations.SaveStageSettings(CurrentTournament);
                else _operations.Save(CurrentTournament);

                // Принудительный пересчёт
                UpdateResultsFromMatches();
                UpdateStatistics();
                RecreateScheduleVM();

                MessageBox.Show("Настройки успешно сохранены и результаты обновлены.", "Сохранение", MessageBoxButton.OK, MessageBoxImage.Information);

                // Обновляем UI
                OnPropertyChanged(nameof(CurrentTournament));
                OnPropertyChanged(nameof(FormatText));
                OnPropertyChanged(nameof(DatesText));
                OnPropertyChanged(nameof(TournamentStatusText));
                OnPropertyChanged(nameof(IsSwiss));
                OnPropertyChanged(nameof(IsOlympic));
            }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                MessageBox.Show($"Ошибка при сохранении настроек: {SportHubBase.Services.ErrorLog.UserMessage(ex)}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        /// Отменяет изменения настроек (перезагружает турнир).
        private void CancelSettings(object parameter)
        {
            if (MessageBox.Show("Отменить все несохраненные изменения?", "Отмена", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                var reloaded = _storage.GetTournamentById(CurrentTournament.Id);
                if (reloaded != null)
                {
                    CurrentTournament = reloaded;
                    RecreateScheduleVM();
                    OnPropertyChanged(nameof(CurrentTournament));
                    OnPropertyChanged(nameof(FormatText));
                    OnPropertyChanged(nameof(DatesText));
                    MessageBox.Show("Изменения отменены.", "Отмена", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
        }

        /// Удаляет турнир с подтверждением.
        private void DeleteTournament(object parameter)
        {
            if (CurrentTournament == null) return;

            var result = MessageBox.Show(
                $"Вы уверены, что хотите удалить турнир \"{CurrentTournament.Name}\"?\n\nЭто действие необратимо!",
                "Удаление турнира",
                MessageBoxButton.YesNo,
                MessageBoxImage.Warning);

            if (result == MessageBoxResult.Yes)
            {
                try
                {
                    _operations.Delete(CurrentTournament);
                    MessageBox.Show("Турнир успешно удален.", "Удаление", MessageBoxButton.OK, MessageBoxImage.Information);

                    // Закрываем окно
                    Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.DataContext == this)?.Close();
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show($"Ошибка при удалении турнира: {SportHubBase.Services.ErrorLog.UserMessage(ex)}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ExportResultsExcel(object parameter)
        {
            if (CurrentResults == null)
            {
                 MessageBox.Show("Нет данных для экспорта.", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Warning);
                 return;
            }

            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = string.Format("Результаты_{0}_{1:yyyyMMdd}", CurrentTournament.Name, DateTime.Now)
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    CurrentResults.ExportToExcel(_excelService, CurrentTournament.Name, sfd.FileName);
                    MessageBox.Show("Экспорт завершен успешно!", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show(string.Format("Ошибка при экспорте: {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)), "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        /// <summary>
        /// Экспортирует все данные текущего турнира в JSON-файл для сайта.
        /// </summary>
        private void ExportTournamentJson(object parameter)
        {
            if (CurrentTournament == null)
            {
                MessageBox.Show("Нет данных о турнире для экспорта.", "Экспорт в JSON", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            try
            {
                SyncTournamentDataBeforeExport();

                string savedFilePath = _jsonExportService.ExportWithDialog(CurrentTournament, CurrentResults, Statistics);

                if (!string.IsNullOrWhiteSpace(savedFilePath))
                {
                    int teamsCount = CurrentTournament.Teams != null ? CurrentTournament.Teams.Count : 0;
                    int matchesCount = CurrentTournament.Matches != null ? CurrentTournament.Matches.Count : 0;

                    string message = string.Format(
                        "Все данные турнира «{0}» успешно экспортированы в JSON-файл!\n\n" +
                        "• Команд: {1}\n" +
                        "• Матчей: {2}\n" +
                        "• Файл: {3}\n\n" +
                        "Данный JSON-файл содержит полную структуру турнира, расписание, сетку, таблицу результатов и статистику и готов для загрузки на сайт.",
                        CurrentTournament.Name,
                        teamsCount,
                        matchesCount,
                        savedFilePath);

                    MessageBox.Show(message, "Экспорт в JSON завершён", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                MessageBox.Show(
                    string.Format("Ошибка при экспорте турнира в JSON: {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)),
                    "Ошибка экспорта",
                    MessageBoxButton.OK,
                    MessageBoxImage.Error);
            }
        }

        /// <summary>
        /// Актуализирует коллекцию команд, расписание и результаты перед экспортом.
        /// </summary>
        private void SyncTournamentDataBeforeExport()
        {
            if (CurrentTournament == null) return;

            if (Teams != null && Teams.Count > 0)
            {
                CurrentTournament.Teams = Teams.ToList();
            }

            if (ScheduleVM != null && ScheduleVM.Matches != null && ScheduleVM.Matches.Count > 0)
            {
                CurrentTournament.Matches = ScheduleVM.Matches.ToList();
            }

            if (Bracket != null)
            {
                CurrentTournament.Bracket = Bracket;
            }

            UpdateResultsFromMatches();
            UpdateStatistics();
        }

        private void ImportTeamsExcel(object parameter)
        {
            var ofd = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx"
            };

            if (ofd.ShowDialog() == true)
            {
                if (MessageBox.Show("ВНИМАНИЕ! Импорт команд полностью очистит текущий турнир.\n" +
                                    "Все текущие команды, матчи и результаты будут удалены.\n\n" +
                                    "Вы уверены, что хотите продолжить?",
                                    "Подтверждение импорта", 
                                    MessageBoxButton.YesNo, 
                                    MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    return;
                }

                try
                {
                    var importedTeams = _excelService.ImportTeams(ofd.FileName);
                    if (importedTeams.Any())
                    {
                        _operations.ReplaceTeams(CurrentTournament, importedTeams);
                        Bracket = null;
                        Teams.Clear();
                        foreach (var team in importedTeams) Teams.Add(team);
                        OnPropertyChanged(nameof(TeamsCount));
                        
                        // ВАЖНО: Загружаем свежий объект из базы для надёжной работы
                        var updated = _storage.GetTournamentById(CurrentTournament.Id);
                        if (updated != null)
                        {
                            CurrentTournament = updated;
                        }

                        OnPropertyChanged(nameof(CurrentTournament));
                        OnPropertyChanged(nameof(IsOlympic));
                        OnPropertyChanged(nameof(IsSwiss));

                        RecreateScheduleVM();
                        
                        if (IsOlympic)
                        {
                            RegenerateBracket();
                        }

                        ScheduleVM.LoadMatches(); // Обновляем через VM
                        GenerateResults();
                        UpdateStatistics();
                        
                        MessageBox.Show($"Импорт завершен! Загружено команд: {importedTeams.Count}.", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show("Файл пуст или имеет неверный формат.", "Предупреждение", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show(string.Format("Ошибка при импорте: {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)), "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void ExportTeamsExcel(object parameter)
        {
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = string.Format("Команды_{0}_{1:yyyyMMdd}", CurrentTournament.Name, DateTime.Now)
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    _excelService.ExportTeams(Teams, sfd.FileName); 
                    MessageBox.Show("Экспорт завершен успешно!", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show(string.Format("Ошибка при экспорте: {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)), "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void DownloadTemplate(object parameter)
        {
            var sfd = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Files (*.xlsx)|*.xlsx",
                FileName = "Шаблон_команд"
            };

            if (sfd.ShowDialog() == true)
            {
                try
                {
                    _excelService.SaveTemplate(sfd.FileName);
                    MessageBox.Show("Шаблон сохранен!", "Успех", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show(string.Format("Ошибка при сохранении шаблона: {0}", SportHubBase.Services.ErrorLog.UserMessage(ex)), "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void OpenMatchCard(object parameter)
        {
            if (parameter is Match match)
            {
                var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive);
                if (GroupPlayoffFormat.AppliesTo(CurrentTournament))
                {
                    bool saved = false;
                    var stageWindow = new MatchDetailsWindow(owner, match.CopyForEdit(), CurrentTournament.Id,
                        _matchService, CanEdit && GroupPlayoffFormat.CanEditMatches(CurrentTournament), edited =>
                        {
                            _operations.SaveStageMatch(CurrentTournament, edited);
                            saved = true;
                        });
                    stageWindow.ShowDialog();
                    if (saved)
                    {
                        ScheduleVM.LoadMatches();
                        UpdateResultsFromMatches();
                        UpdateStatistics();
                        (FinishTournamentCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    }
                    return;
                }
                var window = new MatchDetailsWindow(owner, match, CurrentTournament.Id, _matchService, CanEdit);
                if (window.ShowDialog() == true && CanEdit)
                {
                    UpdateResultsFromMatches();
                    UpdateStatistics();
                    _operations.Save(CurrentTournament);
                }
            }
        }

        private void DrawGroups()
        {
            if (!CanDrawGroups) return;
            if (!int.TryParse(DrawGroupCount, out int groups) || !int.TryParse(DrawQualifiers, out int qualifiers) ||
                !int.TryParse(DrawClassificationRanks, out int classificationRanks))
            {
                MessageBox.Show("Укажите целые числа в настройках групп.", "Жеребьёвка");
                return;
            }
            if (CurrentTournament.Matches.Count > 0 &&
                MessageBox.Show("Новая жеребьёвка заменит текущее расписание и его результаты. Продолжить?",
                    "Жеребьёвка", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            UpdateGroups(() => _operations.DrawGroups(CurrentTournament, groups, qualifiers, DrawBronze, classificationRanks));
        }

        private void UpdateGroups(Action update)
        {
            if (!CanDrawGroups) return;
            try
            {
                update();
                Bracket = CurrentTournament.Bracket;
                ScheduleVM.LoadMatches();
                OnPropertyChanged(nameof(HasUndrawnTeams));
            }
            catch (Exception ex)
            {
                MessageBox.Show(ErrorLog.UserMessage(ex), "Не удалось сформировать группы", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void OpenMatchGraphicCard(object parameter)
        {
            if (parameter is Match match && CurrentTournament != null)
            {
                var owner = Application.Current.Windows.OfType<Window>().FirstOrDefault(x => x.IsActive);
                var cardVm = new MatchCardPreviewViewModel(CurrentTournament, match, _storage, _imageEncoderFactory);
                var previewWindow = new MatchCardPreviewWindow(owner, cardVm);
                previewWindow.ShowDialog();
            }
        }

        private void OnScheduleCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (e.NewItems != null)
            {
                SubscribeToMatches(e.NewItems.Cast<Match>());
            }
            UpdateResultsFromMatches();
            UpdateStatistics();
        }

        private void SubscribeToMatches(IEnumerable<Match> matches)
        {
            foreach (var match in matches)
            {
                match.PropertyChanged -= OnMatchPropertyChanged;
                match.PropertyChanged += OnMatchPropertyChanged;
            }
        }

        private void OnMatchPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!CanEdit) return;

            if (string.IsNullOrEmpty(e.PropertyName) || e.PropertyName == nameof(Match.Team1QuickScore) || e.PropertyName == nameof(Match.Team2QuickScore) || e.PropertyName == nameof(Match.Status))
            {
                UpdateResultsFromMatches();
                UpdateStatistics();
                _operations.Save(CurrentTournament);
            }
        }


        private void SubscribeToBracket(TournamentBracket bracket)
        {
            if (bracket == null) return;
            foreach (var round in bracket.Rounds)
            {
                foreach (var match in round.Matches)
                {
                    match.PropertyChanged -= OnBracketMatchPropertyChanged;
                    match.PropertyChanged += OnBracketMatchPropertyChanged;
                }
            }
            if (bracket.BronzeMatch != null)
            {
                bracket.BronzeMatch.PropertyChanged -= OnBracketMatchPropertyChanged;
                bracket.BronzeMatch.PropertyChanged += OnBracketMatchPropertyChanged;
            }
        }

        private void OnBracketMatchPropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            // Если изменился счёт, продвигаем победителя
            if (CanEdit && (e.PropertyName == "Score" || e.PropertyName == "Score1" || e.PropertyName == "Score2"))
            {
                var match = sender as BracketMatch;
                if (match != null && !match.IsUpdatingScore)
                {
                    match.TryAdvance();
                    CurrentTournament.Bracket?.AutoAdvanceByes();
                    ScheduleVM.LoadMatches();
                    GenerateResults();
                    _operations.Save(CurrentTournament);
                    UpdateStatistics();
                }
            }
        }

        private void RegenerateBracket()
        {
            if (CurrentTournament == null || CurrentTournament.Type != "Олимпийский") return;
            
            var strategy = _scheduleFactory.GetStrategy(CurrentTournament.Type);
            if (strategy == null) return;

            var newBracket = strategy.GenerateBracket(Teams.ToList());
            if (newBracket != null)
            {
                Bracket = newBracket;
                CurrentTournament.Bracket = Bracket;
                Bracket.ReconnectReferences(); // после десериализации
                SubscribeToBracket(Bracket);
                _operations.Save(CurrentTournament);
            }
        }

        public string BracketStatusMessage
        {
            get
            {
                if (CurrentTournament?.Type != "Олимпийский") return null;

                if (Teams.Count < 2)
                    return $"Добавьте ещё {2 - Teams.Count} команду — сетка сгенерируется автоматически";

                if (Bracket == null)
                    return "Сетка ещё не сгенерирована. Нажмите \"Пересоздать сетку\"";

                return null;
            }
        }

        private void RecreateScheduleVM()
        {
            if (ScheduleVM != null)
            {
                if (ScheduleVM.Matches != null)
                    ScheduleVM.Matches.CollectionChanged -= OnScheduleCollectionChanged;
                ScheduleVM.PropertyChanged -= OnScheduleViewModelPropertyChanged;
                ScheduleVM.OnOpenMatchRequest -= OpenMatchCard;
            }

            ScheduleVM = new ScheduleViewModel(CurrentTournament, _storage, _scheduleFactory, _matchService);
            ScheduleVM.OnOpenMatchRequest += OpenMatchCard;
            ScheduleVM.PropertyChanged += OnScheduleViewModelPropertyChanged; // Подписываемся на изменения в ScheduleVM (счётчики)

            if (ScheduleVM.Matches != null)
            {
                // Для избежания дублирования (хотя SubscribeToMatches не делает проверку)
                // Но у нас SubscribeToMatches использует -= затем +=
                SubscribeToMatches(ScheduleVM.Matches); // Подписываемся на матчи из VM
                ScheduleVM.Matches.CollectionChanged += OnScheduleCollectionChanged;
            }

            OnPropertyChanged(nameof(ScheduleVM));
            OnPropertyChanged(nameof(IsGroupPlayoff));
            OnPropertyChanged(nameof(CanDrawGroups));
            OnPropertyChanged(nameof(HasUndrawnTeams));
            var groupPlan = CurrentTournament.Bracket?.GroupStage;
            DrawGroupCount = (groupPlan?.Groups.Count ?? Math.Max(1, Math.Min(2, CurrentTournament.Teams.Count / 2))).ToString();
            DrawQualifiers = (groupPlan?.Qualifiers ?? 2).ToString();
            DrawClassificationRanks = (groupPlan?.ClassificationRanks ?? 0).ToString();
            DrawBronze = groupPlan?.Bronze ?? false;
            OnPropertyChanged(nameof(DrawGroupCount));
            OnPropertyChanged(nameof(DrawQualifiers));
            OnPropertyChanged(nameof(DrawClassificationRanks));
            OnPropertyChanged(nameof(DrawBronze));
        }
    }
}
