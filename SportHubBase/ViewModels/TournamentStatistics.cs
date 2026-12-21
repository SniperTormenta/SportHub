using SportHubBase.Models;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SportHubBase.ViewModels
{
    /// Объект, передаваемый в DataTemplateSelector.
    /// Содержит рассчитанную статистику для отображения.
    public class TournamentStatistics : INotifyPropertyChanged
    {
        public bool IsSupported => string.Equals(SportType, "Волейбол", System.StringComparison.OrdinalIgnoreCase);
        private string _sportType;
        public string SportType
        {
            get => _sportType;
            set { _sportType = value; OnPropertyChanged(); }
        }

        // --- Сводка ---
        public int TotalMatches { get; set; }
        public int PlayedMatches { get; set; }
        public int RemainingMatches { get; set; }
        public long? TotalSets { get; set; }
        public int StraightWins { get; set; }
        public long? TotalBalls { get; set; }
        public string ClosestSet { get; set; } = "—";
        public int FiveSetMatches { get; set; } // Количество пятисетовок (3:2 или 2:3)
        public string MostProductiveMatch { get; set; } = "—"; // Самый результативный матч
        public int TechnicalDefeatsCount { get; set; } // Количество технических поражений
        public double AvgGoals { get; set; } // Средняя сумма мячей обеих команд в сыгранных матчах с известным TotalScore, без технических поражений.

        // --- Лидер ---
        public string LeaderName { get; set; } = "—";
        public string LeaderTeam { get; set; }
        public int LeaderPoints { get; set; }
        public string LeaderForm { get; set; } // W D L W W

        // --- Списки и блоки ---
        public ObservableCollection<StatBlock> ExtraBlocks { get; set; } = new ObservableCollection<StatBlock>();
        public ObservableCollection<MvpItem> TopMvps { get; set; } = new ObservableCollection<MvpItem>();
        public ObservableCollection<TeamMatchHistory> LastMatches { get; set; } = new ObservableCollection<TeamMatchHistory>();

        public event PropertyChangedEventHandler PropertyChanged;
        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }
}
