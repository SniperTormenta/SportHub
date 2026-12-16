// Models/TournamentBracket.cs
using System.Collections.ObjectModel;
using Newtonsoft.Json;
using System.Collections.Generic;
using System.Linq;
using System;

namespace SportHubBase.Models
{
    /// <summary>
    /// Полная модель олимпийской сетки турнира.
    /// Хранит структуру раундов и специальные матчи. Подлежит JSON-сериализации.
    /// </summary>
    public class TournamentBracket
    {
        [JsonProperty("groupStage", NullValueHandling = NullValueHandling.Ignore)]
        public GroupStagePlan GroupStage { get; set; }

        [JsonProperty("preserveStructure")]
        public bool PreserveStructure { get; set; }

        /// <summary>
        /// Список раундов (столбцов) сетки.
        /// </summary>
        [JsonProperty("rounds")]
        public ObservableCollection<BracketRound> Rounds { get; set; } = new ObservableCollection<BracketRound>();

        /// <summary>
        /// Ссылка на матч за 3-е место (бронзовый финал). 
        /// В UI обычно отображается под основным финалом.
        /// </summary>
        [JsonProperty("bronzeMatch")]
        public BracketMatch BronzeMatch { get; set; }

        /// <summary>
        /// Вспомогательный метод для восстановления объектных ссылок (NextMatch, BronzeLoserTarget) 
        /// после десериализации из JSON, используя сохраненные ID.
        /// </summary>
        public void ReconnectReferences()
        {
            if (!PreserveStructure) RestoreStructuralReferences();

            // Собираем все матчи в плоский словарь для быстрого поиска
            var allMatches = Rounds
                .SelectMany(r => r.Matches)
                .ToDictionary(m => m.Id);

            if (BronzeMatch != null && !allMatches.ContainsKey(BronzeMatch.Id))
                allMatches[BronzeMatch.Id] = BronzeMatch;

            foreach (var match in allMatches.Values)
            {
                if (match.NextMatchId.HasValue && allMatches.TryGetValue(match.NextMatchId.Value, out var next))
                {
                    match.NextMatch = next;
                }
                else if (PreserveStructure) match.NextMatch = null;

                if (match.BronzeLoserTargetId.HasValue && allMatches.TryGetValue(match.BronzeLoserTargetId.Value, out var bronze))
                {
                    match.BronzeLoserTarget = bronze;
                }
                else if (PreserveStructure) match.BronzeLoserTarget = null;
            }

            if (!PreserveStructure)
            {
                AutoAdvanceByes();
                ReplayCompletedMatches();
            }
        }

        public void AutoAdvanceByes()
        {
            foreach (var match in Rounds.SelectMany(r => r.Matches).Where(m => m.IsBye))
            {
                match.TryAdvance();
            }
        }

        public void ReplayCompletedMatches()
        {
            foreach (var match in Rounds.SelectMany(r => r.Matches))
            {
                match.TryAdvance();
            }
        }

        private void RestoreStructuralReferences()
        {
            for (int r = 0; r < Rounds.Count - 1; r++)
            {
                var current = Rounds[r];
                var next = Rounds[r + 1];

                for (int i = 0; i < current.Matches.Count; i++)
                {
                    var match = current.Matches[i];
                    int targetIndex = i / 2;

                    if (targetIndex < next.Matches.Count && (!match.NextMatchId.HasValue || match.NextMatch == null))
                    {
                        match.NextMatch = next.Matches[targetIndex];
                        match.IsTeam1InNext = i % 2 == 0;
                    }

                    if (BronzeMatch != null && next.Matches.Count == 1 && !match.BronzeLoserTargetId.HasValue)
                    {
                        match.BronzeLoserTarget = BronzeMatch;
                    }
                }
            }
        }
    }

    public sealed class GroupStagePlan
    {
        public List<List<Guid>> Groups { get; set; } = new List<List<Guid>>();
        public int Qualifiers { get; set; } = 2;
        public bool Bronze { get; set; }
        public int ClassificationRanks { get; set; }
    }
}
