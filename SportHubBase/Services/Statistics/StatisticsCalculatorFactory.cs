using System;
using System.Collections.Generic;
using System.Linq;
using SportHubBase.Interfaces;
using SportHubBase.Models;
using SportHubBase.ViewModels;
using System.Collections.ObjectModel;

namespace SportHubBase.Services.Statistics
{
    public class StatisticsCalculatorFactory : IStatisticsCalculatorFactory
    {
        public IStatisticsCalculator GetCalculator(string sportType)
        {
            if (string.IsNullOrWhiteSpace(sportType))
                return new DefaultStatisticsCalculator();

            switch (sportType.Trim().ToLower())
            {
                case "волейбол":
                    return new VolleyballStatisticsCalculator();
                case "футбол":
                    return new FootballStatisticsCalculator();
                case "баскетбол":
                    return new BasketballStatisticsCalculator();
                default:
                    return new DefaultStatisticsCalculator();
            }
        }
    }

    public class DefaultStatisticsCalculator : IStatisticsCalculator
    {
        public string Name => "По умолчанию";
        public TournamentStatistics Calculate(Tournament t, ObservableCollection<Match> s, IEnumerable<ResultRow> r) =>
            new TournamentStatistics { SportType = t?.SportType ?? "" };
    }

    public class VolleyballStatisticsCalculator : IStatisticsCalculator
    {
        public string Name => "Волейбол";
        
        public TournamentStatistics Calculate(Tournament t, ObservableCollection<Match> schedule, IEnumerable<ResultRow> results)
        {
            var stats = new TournamentStatistics { SportType = "Волейбол" };
            if (t == null || schedule == null) return stats;

            // 1. Сводка
            var matches = schedule.Where(m => m != null && !m.IsBye &&
                !string.Equals(m.Team1?.Trim(), "BYE", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(m.Team2?.Trim(), "BYE", StringComparison.OrdinalIgnoreCase)).ToList();
            var played = matches.Where(IsFinished).ToList();
            var regular = played.Where(m => !IsTechnical(m)).ToList();
            stats.TotalMatches = matches.Count;
            stats.PlayedMatches = played.Count;
            stats.RemainingMatches = stats.TotalMatches - stats.PlayedMatches;
            stats.TechnicalDefeatsCount = played.Count(IsTechnical);

            var names = (t.Teams ?? new List<Team>()).GroupBy(team => team.Id)
                .ToDictionary(g => g.Key, g => g.First().Name);
            string TeamName(Guid? id, string fallback) =>
                id.HasValue && names.TryGetValue(id.Value, out var name) ? name : fallback;
            string Pair(Match m) => $"{TeamName(m.Team1Id, m.Team1)} — {TeamName(m.Team2Id, m.Team2)}";
            int minGap = int.MaxValue;
            long longest = 0;
            int fiveSetCount = 0;
            long totalPoints = 0;
            long maxMatchPoints = -1;
            int scoredMatches = 0;
            Match mostProductiveMatch = null;

            foreach (var match in regular)
            {
                var score = match.Score;
                if (score != null && (score.Left > 0 || score.Right > 0))
                {
                    stats.TotalSets = (stats.TotalSets ?? 0) + score.Left + score.Right;
                    if (score.Left == 0 || score.Right == 0) stats.StraightWins++;
                    if ((score.Left == 3 && score.Right == 2) || (score.Left == 2 && score.Right == 3))
                    {
                        fiveSetCount++;
                    }
                }
                
                // При равной разнице выбираем партию с наибольшим числом мячей.
                if (!string.IsNullOrWhiteSpace(match.SetsBySet))
                {
                    int number = 0;
                    foreach (var raw in match.SetsBySet.Split(';'))
                    {
                        number++;
                        var set = ScorePair.Parse(raw);
                        if (set == null || set.Left == set.Right) continue;
                        int gap = Math.Abs(set.Left - set.Right);
                        long length = (long)set.Left + set.Right;
                        if (gap > minGap || (gap == minGap && length <= longest)) continue;
                        minGap = gap;
                        longest = length;
                        stats.ClosestSet = $"{Pair(match)} · сет {number} · {set}";
                    }
                }

                var points = ScorePair.Parse(match.TotalScore);
                if (points != null)
                {
                        long currentMatchPoints = (long)points.Left + points.Right;
                        totalPoints += currentMatchPoints;
                        scoredMatches++;

                        if (currentMatchPoints > maxMatchPoints)
                        {
                            maxMatchPoints = currentMatchPoints;
                            mostProductiveMatch = match;
                        }
                }
            }
            stats.FiveSetMatches = fiveSetCount;
            if (scoredMatches > 0) stats.TotalBalls = totalPoints;
            // Только реально сыгранные матчи с известным неотрицательным счётом по мячам.
            stats.AvgGoals = scoredMatches > 0 ? Math.Round((double)totalPoints / scoredMatches, 1) : 0;
            
            if (mostProductiveMatch != null)
            {
                stats.MostProductiveMatch = $"{Pair(mostProductiveMatch)} ({mostProductiveMatch.TotalScore})";
            }

            // Сортируем один раз для всех команд, не меняя порядок расписания.
            var ordered = played.OrderByDescending(m => m.MatchNumber ?? 0).ToList();
            var orderedRegular = ordered.Where(m => !IsTechnical(m)).ToList();
            // 2. Лидер
            if (results != null)
            {
                var leader = results.Where(row => row.Place > 0 && row.Wins + row.Losses + row.Draws > 0)
                    .OrderBy(row => row.Place).FirstOrDefault();
                if (leader != null)
                {
                    stats.LeaderName = leader.TeamName;
                    stats.LeaderPoints = leader.Points;
                    stats.LeaderForm = GetTeamForm(t.Teams?.FirstOrDefault(team => team.Name == leader.TeamName), leader.TeamName, ordered);
                }
            }

            // 3. Заполнение ExtraBlocks для динамических карточек
            stats.ExtraBlocks.Clear();
            stats.ExtraBlocks.Add(new StatBlock { Title = "Всего матчей", Value = stats.TotalMatches.ToString(), Color = "#3F51B5" });
            stats.ExtraBlocks.Add(new StatBlock { Title = "Сыграно", Value = stats.PlayedMatches.ToString(), Color = "#4CAF50" });
            stats.ExtraBlocks.Add(new StatBlock { Title = "Осталось", Value = stats.RemainingMatches.ToString(), Color = "#FF9800" });
            stats.ExtraBlocks.Add(new StatBlock { Title = "Пятисетки (3-2)", Value = stats.FiveSetMatches.ToString(), Color = "#E91E63" });
            stats.ExtraBlocks.Add(new StatBlock { Title = "Тех. поражения", Value = stats.TechnicalDefeatsCount.ToString(), Color = "#F44336" });
            stats.ExtraBlocks.Add(new StatBlock { Title = "Лидер", Value = stats.LeaderName, Color = "#9C27B0" });

            // 4. Топ MVP
            var mvpGroups = regular
                .Where(m => !string.IsNullOrWhiteSpace(m.Mvp) && m.Mvp.Trim() != "—")
                .GroupBy(m => m.Mvp.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new { Name = g.Key, Count = g.Count() })
                .OrderByDescending(x => x.Count)
                .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
                .Take(5)
                .ToList();

            foreach (var item in mvpGroups)
            {
                // Попробуем найти команду игрока
                string teamName = "—";
                if (t.Teams != null)
                {
                    var teams = t.Teams.Where(teamObj =>
                        teamObj.Players != null && 
                        teamObj.Players.Any(p => string.Equals(p.Name?.Trim(), item.Name, StringComparison.OrdinalIgnoreCase))).ToList();
                    // При совпадении имён не приписываем награду произвольной команде.
                    if (teams.Count == 1) teamName = teams[0].Name;
                }

                stats.TopMvps.Add(new MvpItem 
                { 
                    PlayerName = item.Name, 
                    TeamName = teamName, 
                    Count = item.Count 
                });
            }

            // Официальная форма для экспорта включает технические результаты, игровая — нет.
            foreach (var team in (t.Teams ?? new List<Team>()).Where(team => !team.IsBye).OrderBy(team => team.Name))
            {
                var games = TeamOutcomes(team, team.Name, orderedRegular).ToList();
                stats.LastMatches.Add(new TeamMatchHistory
                {
                    TeamName = team.Name,
                    Form = GetTeamForm(team, team.Name, ordered),
                    PlayedForm = string.Join(" ", games.Take(5).Reverse()),
                    Games = games.Count,
                    Wins = games.Count(r => r == "W"),
                    Losses = games.Count(r => r == "L")
                });
            }

            return stats;
        }

        private static bool IsTechnical(Match match) => string.Equals(match.Status?.Trim(), "Техническое поражение", StringComparison.OrdinalIgnoreCase);
        private static bool IsFinished(Match match) => IsTechnical(match) || string.Equals(match.Status?.Trim(), "Сыгран", StringComparison.OrdinalIgnoreCase);
        private static bool IsSide(Guid? id, string name, Team team, string teamName) =>
            id.HasValue && team != null ? id.Value == team.Id : string.Equals(name, teamName, StringComparison.OrdinalIgnoreCase);

        private static string GetTeamForm(Team team, string name, IEnumerable<Match> matches) =>
            string.Join(" ", TeamOutcomes(team, name, matches).Take(5).Reverse());

        private static IEnumerable<string> TeamOutcomes(Team team, string name, IEnumerable<Match> matches)
        {
            foreach (var match in matches)
            {
                bool home = IsSide(match.Team1Id, match.Team1, team, name);
                if (!home && !IsSide(match.Team2Id, match.Team2, team, name)) continue;
                var score = match.Score;
                if (score == null || (score.Left == 0 && score.Right == 0)) continue;
                yield return score.Left == score.Right ? "D" : (score.Left > score.Right) == home ? "W" : "L";
            }
        }
    }

    public class FootballStatisticsCalculator : IStatisticsCalculator
    {
        public string Name => "Футбол";
        public TournamentStatistics Calculate(Tournament t, ObservableCollection<Match> s, IEnumerable<ResultRow> r) =>
            new TournamentStatistics { SportType = "Футбол" };
    }

    public class BasketballStatisticsCalculator : IStatisticsCalculator
    {
        public string Name => "Баскетбол";
        public TournamentStatistics Calculate(Tournament t, ObservableCollection<Match> s, IEnumerable<ResultRow> r) =>
            new TournamentStatistics { SportType = "Баскетбол" };
    }
}
