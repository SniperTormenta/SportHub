using SportHubBase.Interfaces;
using SportHubBase.Models;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows.Input;

namespace SportHubBase.ViewModels
{
    public class MatchDetailsViewModel : BaseViewModel
    {
        private readonly Match _match;
        private readonly IStorage _storage;
        private readonly IMatchService _matchService;
        private readonly ISportScoreStrategy _strategy;
        private readonly Action<Match> _saveMatch;

        public MatchEditContext EditContext { get; }
        
        public bool CanEdit { get; }
        public bool IsReadOnly => !CanEdit;

        public string Team1 => _match.Team1;
        public string Team2 => _match.Team2;

        public ObservableCollection<string> PlayersList { get; } = new ObservableCollection<string>();

        public ICommand SaveCommand { get; }
        public ICommand CancelCommand { get; }
        public ICommand OpenCardPreviewCommand { get; }

        public event Action RequestClose;
        public event Action<Match, Guid> RequestOpenCardPreview;

        private string _errorMessage;
        public string ErrorMessage
        {
            get => _errorMessage;
            set { _errorMessage = value; OnPropertyChanged(); }
        }

        public int? MatchNumber
        {
            get => _match.MatchNumber;
            set
            {
                if (_match.MatchNumber != value)
                {
                    _match.MatchNumber = value;
                    OnPropertyChanged();
                }
            }
        }

        private readonly Guid _tournamentId;

        public MatchDetailsViewModel(Match match, Guid tournamentId, IStorage storage, IMatchService matchService,
            ISportScoreStrategy strategy, bool canEdit, Action<Match> saveMatch = null)
        {
            CanEdit = canEdit;
            _tournamentId = tournamentId;
            _match = match ?? throw new ArgumentNullException(nameof(match));
            _storage = storage ?? throw new ArgumentNullException(nameof(storage));
            _matchService = matchService ?? throw new ArgumentNullException(nameof(matchService));
            _strategy = strategy ?? throw new ArgumentNullException(nameof(strategy));
            _saveMatch = saveMatch;

            EditContext = _strategy.CreateEditContext(_match);

            SaveCommand = new RelayCommand(_ => Save());
            CancelCommand = new RelayCommand(_ => Cancel());
            OpenCardPreviewCommand = new RelayCommand(_ => OpenCardPreview());

            LoadPlayersFromTeams(tournamentId);
        }

        private bool ApplyEdit()
        {
            try
            {
                using (_match.BeginUpdate())
                {
                    EditContext.ApplyChanges();
                    _strategy.FinalizeMatch(_match, EditContext);
                }
                return true;
            }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Ввод результата матча", ex);
                ErrorMessage = SportHubBase.Services.ErrorLog.UserMessage(ex);
                return false;
            }
        }

        private void OpenCardPreview()
        {
            if (CanEdit && !ApplyEdit()) return;
            RequestOpenCardPreview?.Invoke(_match, _tournamentId);
        }
        private void LoadPlayersFromTeams(Guid tournamentId)
        {
            PlayersList.Clear();
            
            var tournament = _storage.GetTournamentById(tournamentId);
            if (tournament == null || tournament.Teams == null)
                return;

            var team1 = tournament.Teams.FirstOrDefault(t => 
                (_match.Team1Id.HasValue ? t.Id == _match.Team1Id : string.Equals(t.Name, _match.Team1, StringComparison.OrdinalIgnoreCase)));
            var team2 = tournament.Teams.FirstOrDefault(t => 
                (_match.Team2Id.HasValue ? t.Id == _match.Team2Id : string.Equals(t.Name, _match.Team2, StringComparison.OrdinalIgnoreCase)));

            if (team1 != null && team1.Players != null)
            {
                foreach (var player in team1.Players)
                {
                    if (!string.IsNullOrWhiteSpace(player.Name) && !PlayersList.Contains(player.Name))
                        PlayersList.Add(player.Name);
                }
            }

            if (team2 != null && team2.Players != null)
            {
                foreach (var player in team2.Players)
                {
                    if (!string.IsNullOrWhiteSpace(player.Name) && !PlayersList.Contains(player.Name))
                        PlayersList.Add(player.Name);
                }
            }
        }

        private void Save()
        {
            ErrorMessage = string.Empty;

            if (_saveMatch == null && MatchNumber.HasValue)
            {
                var tournament = _storage.GetTournamentById(_tournamentId);
                
                if (tournament != null && tournament.Matches != null)
                {
                    if (!_matchService.ValidateUniqueNumber(_match, tournament.Matches))
                    {
                        ErrorMessage = $"Номер матча {MatchNumber} уже занят.";
                        return;
                    }
                }
            }

            if (!CanEdit || !ApplyEdit()) return;

            try { _saveMatch?.Invoke(_match); }
            catch (Exception ex)
            {
                SportHubBase.Services.ErrorLog.Write("Сохранение матча", ex);
                ErrorMessage = SportHubBase.Services.ErrorLog.UserMessage(ex);
                return;
            }

            RequestClose?.Invoke();
        }

        private void Cancel()
        {
            RequestClose?.Invoke();
        }
    }
}
