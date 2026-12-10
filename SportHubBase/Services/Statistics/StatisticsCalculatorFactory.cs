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
                !string.Equals(m.Team1, "BYE", StringComparison.OrdinalIgnoreCase)).ToList();
            var played = matches.Where(IsFinished).ToList();
            var regular = played.Where(m => !IsTechnical(m)).ToList();
            stats.TotalMatches = matches.Count;
            stats.PlayedMatches = played.Count;
            stats.RemainingMatches = stats.TotalMatches - stats.PlayedMatches;
            stats.TechnicalDefeatsCount = played.Count(IsTechnical);

            // Считаем количество пятисетовок и самый результативный матч
            int fiveSetCount = 0;
            long totalPoints = 0;
            long maxMatchPoints = -1;
            int scoredMatches = 0;
            Match mostProductiveMatch = null;

            foreach (var match in regular)
            {
                var score = match.Score;
                if (score != null)
                {
                    if ((score.Left == 3 && score.Right == 2) || (score.Left == 2 && score.Right == 3))
                    {
                        fiveSetCount++;
                    }
                }
                
                // Считаем общее количество мячей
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
            // Только реально сыгранные матчи с известным неотрицательным счётом по мячам.
            stats.AvgGoals = scoredMatches > 0 ? Math.Round((double)totalPoints / scoredMatches, 1) : 0;
            
            if (mostProductiveMatch != null)
            {
                stats.MostProductiveMatch = string.Format("{0} — {1} ({2})", 
                    mostProductiveMatch.Team1, mostProductiveMatch.Team2, mostProductiveMatch.TotalScore);
            }

            // 2. Лидер
            if (results != null)
            {
                var leader = results.Where(row => row.Place > 0 && row.Wins + row.Losses + row.Draws > 0)
                    .OrderBy(row => row.Place).FirstOrDefault();
                if (leader != null)
                {
                    stats.LeaderName = leader.TeamName;
                    stats.LeaderPoints = leader.Points;
                    stats.LeaderForm = GetTeamForm(t.Teams?.FirstOrDefault(team => team.Name == leader.TeamName), leader.TeamName, played);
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

            // 4. Последние матчи - показываем команды с их формой
            // Получаем все команды, участвовавшие в турнире
            foreach (var team in (t.Teams ?? new List<Team>()).Where(team => !team.IsBye).OrderBy(team => team.Name).Take(8))
            {
                var form = GetTeamForm(team, team.Name, played);
                stats.LastMatches.Add(new TeamMatchHistory
                {
                    TeamName = team.Name,
                    Form = form
                });
            }

            return stats;
        }

        private static bool IsTechnical(Match match) => string.Equals(match.Status?.Trim(), "Техническое поражение", StringComparison.OrdinalIgnoreCase);
        private static bool IsFinished(Match match) => IsTechnical(match) || string.Equals(match.Status?.Trim(), "Сыгран", StringComparison.OrdinalIgnoreCase);
        private static bool IsSide(Guid? id, string name, Team team, string teamName) =>
            id.HasValue && team != null ? id.Value == team.Id : string.Equals(name, teamName, StringComparison.OrdinalIgnoreCase);

        private string GetTeamForm(Team team, string teamName, IEnumerable<Match> schedule)
        {
            var playedMatches = schedule
                .Where(m => m.Score != null && (IsSide(m.Team1Id, m.Team1, team, teamName) || IsSide(m.Team2Id, m.Team2, team, teamName)))
                .OrderByDescending(m => m.MatchNumber.HasValue ? m.MatchNumber.Value : 0) // Последние матчи первыми
                .Take(5)
                .Reverse(); // Чтобы выводить слева направо (от старого к новому) или наоборот? 
                // Обычно "Form" пишут L W W D W (справа - последний).
                // User asked: "W L W W D" -> давайте сделаем слева направо: самый давний -> самый последний из 5.

            var form = new List<string>();

            foreach (var m in playedMatches)
            {
                bool isTeam1 = IsSide(m.Team1Id, m.Team1, team, teamName);
                var score = m.Score;
                if (score == null) continue;
                int s1 = score.Left, s2 = score.Right;
                if (isTeam1)
                {
                    if (s1 > s2) form.Add("W");
                    else if (s1 < s2) form.Add("L");
                    else form.Add("D");
                }
                else
                {
                    if (s2 > s1) form.Add("W");
                    else if (s2 < s1) form.Add("L");
                    else form.Add("D");
                }
            }

            return string.Join(" ", form);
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
