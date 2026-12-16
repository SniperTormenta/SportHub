using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using SportHubBase.Interfaces;
using SportHubBase.Models;
using SportHubBase.Services.Scheduling;

namespace SportHubBase.ViewModels
{
    public class AddTeamViewModel : BaseViewModel
    {
        private readonly IStorage _storage;
        private readonly IExcelService _excelService;
        private readonly Guid _tournamentId;
        private readonly Team _existingTeam;

        public const int MinTeamLogoPixels = 32;
        public const int MaxTeamLogoPixels = 512;
        public const int MaxNormalizedLogoPixels = 128;

        public string TeamName { get; set; }

        private string _logoUrl;
        public string LogoUrl
        {
            get => _logoUrl;
            set
            {
                _logoUrl = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasLogo));
            }
        }

        public bool HasLogo => !string.IsNullOrWhiteSpace(_logoUrl);

        public string LogoSizeCaption => string.Format("от {0}×{0} до {1}×{1} пикс.", MinTeamLogoPixels, MaxTeamLogoPixels);

        public string LogoSizeLimitHint => string.Format(
            "Ограничение размера: от {0}×{0} до {1}×{1} пикселей (PNG, JPG, BMP). Изображение автоматически подгоняется под размер рамки, чтобы идеально вставать в карточку матча и список команд.",
            MinTeamLogoPixels, MaxTeamLogoPixels);

        // Выбранный капитан из ComboBox
        private Player _selectedCaptain;
        public Player SelectedCaptain
        {
            get => _selectedCaptain;
            set
            {
                _selectedCaptain = value;
                UpdateCaptainInPlayers();
                OnPropertyChanged();
            }
        }

        // Для обратной совместимости - имя капитана
        public string SelectedCaptainName => SelectedCaptain?.Name;

        public ObservableCollection<Player> Players { get; } = new ObservableCollection<Player>();

        public int PlayersCount => Players.Count;

        public string PlayersCountText => $"Игроков: {Players.Count} ({(SelectedCaptain != null ? "1 капитан" : "0 капитанов")})";

        public ICommand AddPlayerCommand { get; }
        public ICommand RemovePlayerCommand { get; }
        public ICommand SaveTeamCommand { get; }
        public ICommand DeleteTeamCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand ImportExcelCommand { get; }
        public ICommand DownloadTemplateCommand { get; }
        public ICommand MakeCaptainCommand { get; }
        public ICommand SelectLogoCommand { get; }
        public ICommand ClearLogoCommand { get; }

        public event Action<bool> RequestClose;

        // Режим редактирования, если передана существующая команда
        public bool IsEditMode => _existingTeam != null;

        public AddTeamViewModel(Guid tournamentId, IStorage storage, IExcelService excelService, Team existingTeam = null)
        {
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _excelService = excelService ?? throw new ArgumentNullException(nameof(excelService));
            _tournamentId = tournamentId;
            _existingTeam = existingTeam;

            AddPlayerCommand = new RelayCommand(_ => AddPlayer());
            RemovePlayerCommand = new RelayCommand(RemovePlayer, p => p is Player);
            SaveTeamCommand = new RelayCommand(_ => SaveTeam(), _ => CanSaveTeam());
            CancelCommand = new RelayCommand(_ => RequestClose?.Invoke(false));

            DeleteTeamCommand = new RelayCommand(_ => DeleteTeam(), _ => IsEditMode);

            ImportExcelCommand = new RelayCommand(_ => ImportExcel());
            DownloadTemplateCommand = new RelayCommand(_ => DownloadTemplate());
            MakeCaptainCommand = new RelayCommand(MakeCaptain, p => p is Player);
            SelectLogoCommand = new RelayCommand(_ => SelectLogo());
            ClearLogoCommand = new RelayCommand(_ => LogoUrl = string.Empty);

            // Если редактируем существующую команду — подставляем её данные
            if (_existingTeam != null)
            {
                TeamName = _existingTeam.Name;
                OnPropertyChanged(nameof(TeamName));
                LogoUrl = _existingTeam.LogoUrl;

                // Загружаем сохранённый состав, если есть
                if (_existingTeam.Players != null && _existingTeam.Players.Any())
                {
                    foreach (var p in _existingTeam.Players)
                    {
                        Players.Add(p);
                    }

                    OnPropertyChanged(nameof(PlayersCount));

                    var captain = _existingTeam.Players.FirstOrDefault(p => p.IsCaptain)
                                  ?? _existingTeam.Players.FirstOrDefault();
                    if (captain != null)
                    {
                        SelectedCaptain = captain;
                    }
                }
                else if (!string.IsNullOrWhiteSpace(_existingTeam.Captain))
                {
                    // Если старые данные без списка игроков — создаём капитана как единственного игрока
                    var captainPlayer = new Player
                    {
                        Name = _existingTeam.Captain,
                        IsCaptain = true
                    };
                    Players.Add(captainPlayer);
                    OnPropertyChanged(nameof(PlayersCount));

                    SelectedCaptain = captainPlayer;
                }
            }
        }

        private void SelectLogo()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Title = string.Format("Выберите аватарку команды (от {0}x{0} до {1}x{1} пикс.)", MinTeamLogoPixels, MaxTeamLogoPixels),
                Filter = "Изображения (*.png;*.jpg;*.jpeg;*.bmp)|*.png;*.jpg;*.jpeg;*.bmp|Все файлы (*.*)|*.*"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    byte[] rawBytes = System.IO.File.ReadAllBytes(dialog.FileName);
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

                        if (width < MinTeamLogoPixels || height < MinTeamLogoPixels ||
                            width > MaxTeamLogoPixels || height > MaxTeamLogoPixels)
                        {
                            MessageBox.Show(
                                string.Format(
                                    "Размер выбранного изображения ({0}×{1} пикс.) не соответствует ограничениям.\n\n" +
                                    "Допустимый размер аватарки команды: от {2}×{2} до {3}×{3} пикселей.\n" +
                                    "Пожалуйста, выберите изображение подходящего размера.",
                                    width, height, MinTeamLogoPixels, MaxTeamLogoPixels),
                                "Ограничение размера изображения",
                                MessageBoxButton.OK,
                                MessageBoxImage.Warning);
                            return;
                        }

                        double scale = 1.0;
                        if (width > MaxNormalizedLogoPixels || height > MaxNormalizedLogoPixels)
                        {
                            scale = Math.Min(
                                (double)MaxNormalizedLogoPixels / width,
                                (double)MaxNormalizedLogoPixels / height);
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

                    LogoUrl = "base64:" + Convert.ToBase64String(normalizedPngBytes);
                }
                catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                    MessageBox.Show("Не удалось загрузить изображение аватарки команды:\n" + SportHubBase.Services.ErrorLog.UserMessage(ex),
                        "Ошибка загрузки", MessageBoxButton.OK, MessageBoxImage.Error);
                }
            }
        }

        private void AddPlayer()
        {
            Players.Add(new Player { Name = "" }); // Пустое имя — пользователь введёт
            OnPropertyChanged(nameof(PlayersCount));
            OnPropertyChanged(nameof(PlayersCountText));
        }

        private void RemovePlayer(object parameter)
        {
            if (parameter is Player player)
            {
                Players.Remove(player);
                OnPropertyChanged(nameof(PlayersCount));
                UpdateCaptainInPlayers(); // На случай удаления капитана
                OnPropertyChanged(nameof(PlayersCountText));
            }
        }

        private void MakeCaptain(object parameter)
        {
            if (parameter is Player newCaptain)
            {
                SelectedCaptain = newCaptain;
                OnPropertyChanged(nameof(PlayersCountText));
            }
        }

        // Обновляем IsCaptain у всех игроков
        private void UpdateCaptainInPlayers()
        {
            foreach (var player in Players)
            {
                player.IsCaptain = player == SelectedCaptain;
            }
        }

        private bool CanSaveTeam()
        {
            return !string.IsNullOrWhiteSpace(TeamName) &&
                   Players.Count > 0 &&
                   SelectedCaptain != null;
        }

        private void SaveTeam()
        {
            // 1. Проверка дублей игроков (твой текущий код)
            var groups = Players.Where(p => !string.IsNullOrWhiteSpace(p.Name))
                                .GroupBy(p => p.Name.Trim(), StringComparer.OrdinalIgnoreCase)
                                .Where(g => g.Count() > 1);

            foreach (var group in groups)
            {
                var name = group.Key;
                var res = MessageBox.Show(
                    $"Игрок с именем \"{name}\" уже есть в команде. Добавить дубликат или отменить?",
                    "Проверка уникальности",
                    MessageBoxButton.OKCancel,
                    MessageBoxImage.Warning);

                if (res != MessageBoxResult.OK) return;
            }

            try
            {
                var tournament = _storage.GetTournamentById(_tournamentId);
                if (tournament == null) return;

                // 2. НОВАЯ ПРОВЕРКА: Уникальность названия команды
                string newTeamName = TeamName.Trim();
                if (GroupPlayoffFormat.AppliesTo(tournament) && string.Equals(newTeamName, "BYE", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Название BYE зарезервировано для пропуска тура.");
                bool isDuplicateTeam = tournament.Teams.Any(t =>
                    string.Equals(t.Name, newTeamName, StringComparison.OrdinalIgnoreCase) &&
                    (_existingTeam == null || t.Id != _existingTeam.Id)); // Игнорируем саму себя при редактировании

                if (isDuplicateTeam)
                {
                    MessageBox.Show($"Команда с названием \"{newTeamName}\" уже существует в этом турнире.",
                        "Ошибка сохранения", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }

                if (_existingTeam == null)
                {
                    var newTeam = new Team
                    {
                        Id = Guid.NewGuid(),
                        Name = newTeamName,
                        LogoUrl = LogoUrl,
                        Captain = SelectedCaptain?.Name ?? "Капитан не выбран",
                        Players = Players.ToList()
                    };
                    tournament.Teams.Add(newTeam);
                }
                else
                {
                    var teamToUpdate = tournament.Teams.FirstOrDefault(t => t.Id == _existingTeam.Id)
                                    ?? tournament.Teams.FirstOrDefault(t => t.Name == _existingTeam.Name && t.Captain == _existingTeam.Captain);

                    if (teamToUpdate != null)
                    {
                        teamToUpdate.Name = newTeamName;
                        teamToUpdate.LogoUrl = LogoUrl;
                        teamToUpdate.Captain = SelectedCaptain?.Name ?? "Капитан не выбран";
                        teamToUpdate.Players = Players.ToList();
                    }
                }

                _storage.UpdateTournament(tournament);
                RequestClose?.Invoke(true);
            }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ошибка операции", ex);
                // Перехватываем ошибки БД
                MessageBox.Show($"Произошла ошибка при сохранении команды в базу данных:\n{SportHubBase.Services.ErrorLog.UserMessage(ex)}",
                    "Ошибка БД", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void DeleteTeam()
        {
            if (!IsEditMode || _existingTeam == null) return;
            var result = MessageBox.Show(
                "Убрать команду из турнира и удалить все её встречи, включая сыгранные?\n\n" +
                "Таблица будет пересчитана по оставшимся матчам. Их пары, туры, номера, даты и счёт сохранятся.",
                "Снятие команды", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (result != MessageBoxResult.Yes) return;
            try
            {
                var tournament = _storage.GetTournamentById(_tournamentId)
                    ?? throw new InvalidOperationException("Турнир не найден.");
                new SportHubBase.Services.TournamentOperationsService(_storage).RemoveTeam(tournament, _existingTeam.Id);
                RequestClose?.Invoke(true);
            }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Снятие команды", ex);
                MessageBox.Show(SportHubBase.Services.ErrorLog.UserMessage(ex),
                    "Не удалось убрать команду", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }
        private void ImportExcel()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Excel Files|*.xlsx;*.xls",
                Title = "Выберите файл с составом"
            };

            if (dialog.ShowDialog() == true)
            {
                var importedPlayers = _excelService.ImportPlayers(dialog.FileName);
                if (importedPlayers.Count == 0)
                {
                    MessageBox.Show("Файл пуст или имеет неверный формат.", "Ошибка импорта", MessageBoxButton.OK, MessageBoxImage.Error);
                    return;
                }

                int addedCount = 0;
                int skippedCount = 0;
                
                // Проверки импорта на дублирования с ТЕКУЩИМ списком
                var duplicates = importedPlayers.Where(ip => Players.Any(p => string.Equals(p.Name, ip.Name, StringComparison.OrdinalIgnoreCase))).ToList();
                bool addAllDuplicates = false;

                if (duplicates.Any())
                {
                    var res = MessageBox.Show($"Найдено {duplicates.Count} дубликатов при импорте. Добавить всех или пропустить дубли?", "Дубликаты в Excel", MessageBoxButton.YesNo, MessageBoxImage.Question);
                    addAllDuplicates = (res == MessageBoxResult.Yes);
                }

                foreach (var player in importedPlayers)
                {
                    bool isDuplicate = Players.Any(p => string.Equals(p.Name, player.Name, StringComparison.OrdinalIgnoreCase));
                    if (isDuplicate && !addAllDuplicates)
                    {
                        skippedCount++;
                        continue;
                    }

                    Players.Add(player);
                    addedCount++;
                }

                OnPropertyChanged(nameof(PlayersCount));
                OnPropertyChanged(nameof(PlayersCountText));

                if (SelectedCaptain == null && Players.Any())
                {
                    SelectedCaptain = Players.First();
                }

                MessageBox.Show($"Импорт завершён.\nУспешно добавлено игроков: {addedCount}\nПропущено дубликатов: {skippedCount}", "Импорт", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }

        private void DownloadTemplate()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "Excel Files|*.xlsx",
                Title = "Сохранить шаблон импорта игроков",
                FileName = "PlayersTemplate.xlsx"
            };

            if (dialog.ShowDialog() == true)
            {
                _excelService.SavePlayersTemplate(dialog.FileName);
                MessageBox.Show("Шаблон успешно сохранён.", "Шаблон", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
    }

}
