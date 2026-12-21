// Models/Match.cs
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace SportHubBase.Models
{
    /// <summary>
    /// Простая модель матча для расписания.
    /// Теперь хранит статус, быстрый счёт и дополнительные данные карточки матча.
    /// </summary>
    public class Match : INotifyPropertyChanged
    {
        private int _round;
        private string _team1;
        private string _team2;
        private string _status = "Не сыгран";
        private string _team1QuickScore;
        private string _team2QuickScore;
        private string _setsScore;
        private string _setsBySet;
        private string _totalScore;
        private string _duration;
        private string _referee;
        private string _location;
        private string _mvp;
        private bool _isBye;
        private string _team1Color;
        private string _team2Color;
        private DateTime? _matchDate;
        private string _startTime;

        public Guid Id { get; set; } = Guid.NewGuid();

        public Guid? Team1Id { get; set; }
        public Guid? Team2Id { get; set; }

        [Newtonsoft.Json.JsonIgnore]
        public ScorePair Score => ScorePair.ForMatch(this);

        public Guid? CreatedByUserId { get; set; }
        
        public Guid? WinnerId { get; set; }

        /// <summary>
        /// Порядковый номер матча (для поиска и отображения).
        /// </summary>
        public int? MatchNumber { get; set; }

        public int Round
        {
            get => _round;
            set => SetField(ref _round, value);
        }

        private string _roundName;
        [Newtonsoft.Json.JsonIgnore]
        public string RoundName
        {
            get => _roundName;
            set => SetField(ref _roundName, value);
        }

        public string Team1
        {
            get => _team1;
            set => SetField(ref _team1, value);
        }

        public string Team2
        {
            get => _team2;
            set => SetField(ref _team2, value);
        }

        /// <summary>
        /// Статус матча: Не сыгран / Идёт / Сыгран / Перенесён и т.д.
        /// </summary>
        public string Status
        {
            get => _status;
            set => SetField(ref _status, value);
        }

        /// <summary>
        /// Быстрый ввод счёта слева (для списков).
        /// </summary>
        public string Team1QuickScore
        {
            get => _team1QuickScore;
            set => SetField(ref _team1QuickScore, value);
        }

        /// <summary>
        /// Быстрый ввод счёта справа (для списков).
        /// </summary>
        public string Team2QuickScore
        {
            get => _team2QuickScore;
            set => SetField(ref _team2QuickScore, value);
        }

        /// <summary>
        /// Счёт по сетам, например "3:1".
        /// </summary>
        public string SetsScore
        {
            get => _setsScore;
            set => SetField(ref _setsScore, value);
        }

        /// <summary>
        /// Счёт матчей по сетам (детализация, например "25:20, 21:25...").
        /// </summary>
        public string SetsBySet
        {
            get => _setsBySet;
            set => SetField(ref _setsBySet, value);
        }

        /// <summary>
        /// Общий счёт мячей, например "75:68".
        /// </summary>
        public string TotalScore
        {
            get => _totalScore;
            set => SetField(ref _totalScore, value);
        }

        /// <summary>
        /// Длительность матча (в минутах или формате HH:MM).
        /// </summary>
        public string Duration
        {
            get => _duration;
            set => SetField(ref _duration, value);
        }

        public string Referee
        {
            get => _referee;
            set => SetField(ref _referee, value);
        }

        public string Location
        {
            get => _location;
            set => SetField(ref _location, value);
        }

        /// <summary>
        /// MVP матча (один игрок из обеих команд).
        /// </summary>
        public string Mvp
        {
            get => _mvp;
            set => SetField(ref _mvp, value);
        }

        /// <summary>
        /// Указывает, пропускает ли команда тур (технический Bye).
        /// </summary>
        public bool IsBye
        {
            get => _isBye || string.Equals(Team2, "BYE", StringComparison.OrdinalIgnoreCase);
            set => SetField(ref _isBye, value);
        }

        /// <summary>
        /// Цвет (сторона) первой команды (White / Black / Home / Away).
        /// </summary>
        public string Team1Color
        {
            get => _team1Color;
            set => SetField(ref _team1Color, value);
        }

        /// <summary>
        /// Цвет (сторона) второй команды.
        /// </summary>
        public string Team2Color
        {
            get => _team2Color;
            set => SetField(ref _team2Color, value);
        }

        /// <summary>
        /// Дата проведения матча (если указана).
        /// </summary>
        public DateTime? MatchDate
        {
            get => _matchDate;
            set => SetField(ref _matchDate, value);
        }

        /// <summary>
        /// Время начала матча (например "20:00").
        /// </summary>
        public string StartTime
        {
            get => _startTime;
            set => SetField(ref _startTime, value);
        }

        public event PropertyChangedEventHandler PropertyChanged;

        internal Match CopyForEdit()
        {
            var copy = (Match)MemberwiseClone();
            copy.PropertyChanged = null;
            return copy;
        }

        private int _updateDepth;
        private bool _pendingNotification;
        public IDisposable BeginUpdate()
        {
            _updateDepth++;
            return new UpdateScope(this);
        }

        private sealed class UpdateScope : IDisposable
        {
            private Match _match;
            public UpdateScope(Match match) { _match = match; }
            public void Dispose()
            {
                if (_match == null) return;
                var match = _match;
                _match = null;
                if (--match._updateDepth == 0 && match._pendingNotification)
                {
                    match._pendingNotification = false;
                    match.OnPropertyChanged(string.Empty);
                }
            }
        }

        protected virtual void OnPropertyChanged([CallerMemberName] string propertyName = null)
        {
            if (_updateDepth > 0) { _pendingNotification = true; return; }
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }

        protected bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return false;

            field = value;
            OnPropertyChanged(propertyName);
            if (propertyName == nameof(Team1QuickScore) || propertyName == nameof(Team2QuickScore) || propertyName == nameof(SetsScore))
                OnPropertyChanged(nameof(Score));
            return true;
        }
    }
}


