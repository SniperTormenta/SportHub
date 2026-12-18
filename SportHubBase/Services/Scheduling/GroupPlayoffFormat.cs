using SportHubBase.Models;
using SportHubBase.Services.Results;
using SportHubBase.Services.Results.Data;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace SportHubBase.Services.Scheduling
{
    public sealed class GroupPlayoffFormat : IScheduleStrategy
    {
        public const string Type = "Групповой этап + плей-офф";

        public string Name => Type;
        public bool IsImplemented => true;
        public static bool IsType(string type) => new[] { Type, "Группы + плей-офф", "Многоэтапный", "Поэтапный", "Зимний движ" }
            .Contains(type?.Trim(), StringComparer.OrdinalIgnoreCase);
        public static bool AppliesTo(Tournament tournament) => IsType(tournament?.Type);
        public IEnumerable<Match> GenerateSchedule(IList<Team> teams) => Enumerable.Empty<Match>();
        public TournamentBracket GenerateBracket(IList<Team> teams) => null;

        public static void UpgradeLegacy(Tournament tournament)
        {
            if (tournament.Type != "Зимний движ") return;
            tournament.Type = Type;
            if (tournament.Matches == null || tournament.Matches.Count == 0) return;

            var groupRounds = new[] { (First: 1, Last: 3), (First: 4, Last: 6) };
            var plan = new GroupStagePlan { Qualifiers = 2, Bronze = true, ClassificationRanks = 1 };
            foreach (var range in groupRounds)
            {
                var group = tournament.Matches.Where(m => m.Round >= range.First && m.Round <= range.Last)
                    .OrderBy(m => m.Round).ThenBy(m => m.Id).ToList();
                plan.Groups.Add(group.SelectMany(m => new[] { m.Team1Id, m.Team2Id })
                    .Where(id => id.HasValue).Select(id => id.Value).Distinct().ToList());
            }
            var rounds = new Dictionary<int, int> { [1] = 1, [2] = 1, [3] = 1, [4] = 2, [5] = 2, [6] = 2,
                [7] = -5, [8] = -1, [9] = -2, [10] = -3, [11] = -4 };
            foreach (var match in tournament.Matches)
                if (rounds.TryGetValue(match.Round, out int round)) match.Round = round;
            tournament.Bracket = new TournamentBracket { GroupStage = plan };
        }

        public static bool CanEditMatches(Tournament tournament) =>
            !string.Equals(tournament.Status, "Завершён", StringComparison.OrdinalIgnoreCase);

        public static List<Match> Draw(Tournament tournament, int groupCount, GroupStagePlan plan)
        {
            var entrants = tournament.Teams.Where(t => !t.IsBye).ToList();
            if (groupCount < 1 || groupCount > entrants.Count || entrants.Count < 2)
                throw new ArgumentException("Укажите число групп от 1 до числа команд. Для жеребьёвки нужны хотя бы две команды.");

            var random = new Random();
            for (int i = entrants.Count - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                var team = entrants[i];
                entrants[i] = entrants[j];
                entrants[j] = team;
            }

            plan.Groups = Enumerable.Range(0, groupCount).Select(_ => new List<Guid>()).ToList();
            for (int i = 0; i < entrants.Count; i++) plan.Groups[i % groupCount].Add(entrants[i].Id);

            var teams = entrants.ToDictionary(t => t.Id);
            var berger = new RoundRobinBergerScheduleStrategy();
            var matches = new List<Match>();
            for (int i = 0; i < groupCount; i++)
            {
                foreach (var match in berger.GenerateSchedule(plan.Groups[i].Select(id => teams[id]).ToList()))
                {
                    match.Round = i + 1;
                    matches.Add(match);
                }
            }
            new MatchService().AssignAutoNumbers(matches);
            return matches;
        }

        public static Dictionary<string, RoundRobinResultsData> GroupResults(Tournament tournament, IEnumerable<Match> matches)
        {
            var result = new Dictionary<string, RoundRobinResultsData>();
            var plan = tournament.Bracket?.GroupStage;
            if (plan == null) return result;
            var teams = tournament.Teams.ToDictionary(t => t.Id);
            for (int i = 0; i < plan.Groups.Count; i++)
            {
                var group = plan.Groups[i].Where(teams.ContainsKey).Select(id => teams[id]).ToList();
                var schedule = new ObservableCollection<Match>(matches.Where(m => m.Round == i + 1));
                result.Add(GroupName(i), new RoundRobinResultsProvider().ComputeTable(tournament, schedule, group, seedGroups: true));
            }
            return result;
        }

        private static string GroupName(int index) =>
            "Группа " + (index < 26 ? ((char)('A' + index)).ToString() : (index + 1).ToString());

        public static string ScheduleMessage(Tournament tournament)
        {
            var plan = tournament.Bracket?.GroupStage;
            if (plan == null) return "Настройте группы и проведите жеребьёвку, чтобы создать расписание.";
            if (tournament.Teams.Any(t => !t.IsBye && !plan.Groups.Any(g => g.Contains(t.Id))))
                return "В списке есть команды вне жеребьёвки. Их можно добавить в действующие группы без новой жеребьёвки.";
            return (plan.Qualifiers > 0 || plan.ClassificationRanks > 0) &&
                tournament.Matches.Any(m => m.Round > 0 && !HasResult(m))
                ? "Пары плей-офф определятся после завершения группового этапа."
                : string.Empty;
        }

        public static bool IsComplete(Tournament tournament) =>
            tournament.Matches.Count > 0 && tournament.Matches.All(m => HasResult(m) && (m.Round > 0 || Winner(m).HasValue));

        public static List<Match> ApplyResult(Tournament tournament, Match edited)
        {
            if (!CanEditMatches(tournament))
                throw new InvalidOperationException("Результаты завершённого турнира изменить нельзя.");
            if (IsFinishedMatch(edited) && edited.Score == null)
                throw new InvalidOperationException("Укажите счёт завершённого матча.");
            if (edited.Round < 0 && HasResult(edited) && !Winner(edited).HasValue)
                throw new InvalidOperationException("В матче плей-офф должен быть победитель.");

            return Project(tournament, tournament.Matches.Select(m => m.Id == edited.Id ? edited : m).ToList(), true).Matches;
        }

        public static List<Match> Rebuild(Tournament tournament, List<Match> matches) => Project(tournament, matches, true).Matches;

        public static List<PlayoffCard> Preview(Tournament tournament)
        {
            var cards = new List<PlayoffCard>();
            Project(tournament, tournament.Matches, false, cards);
            return cards;
        }

        public static Dictionary<int, string> RoundNames(Tournament tournament) =>
            Project(tournament, tournament.Matches, false).Names;

        public static IEnumerable<KeyValuePair<int, Guid>> Placements(Tournament tournament, List<Match> matches)
        {
            foreach (var slot in Project(tournament, matches, false).Places)
            {
                var match = matches.FirstOrDefault(m => m.Round == slot.Key);
                var winner = Winner(match);
                var loser = Loser(match);
                if (!winner.HasValue || !loser.HasValue) continue;
                yield return new KeyValuePair<int, Guid>(slot.Value, winner.Value);
                yield return new KeyValuePair<int, Guid>(slot.Value + 1, loser.Value);
            }
        }

        private static (List<Match> Matches, Dictionary<int, string> Names, Dictionary<int, int> Places) Project(
            Tournament tournament, List<Match> previous, bool rebuild, List<PlayoffCard> cards = null)
        {
            var next = previous.Where(m => m.Round > 0).ToList();
            var names = new Dictionary<int, string>();
            var places = new Dictionary<int, int>();
            var plan = tournament.Bracket?.GroupStage;
            if (plan == null) return (previous, names, places);

            var teams = tournament.Teams.ToDictionary(t => t.Id);
            var groups = plan.Groups.Select(g => g.Where(teams.ContainsKey).ToList()).ToList();
            for (int i = 0; i < groups.Count; i++) names.Add(i + 1, GroupName(i));
            bool pending = next.Any(m => !HasResult(m));
            if (pending && cards == null)
            {
                if (rebuild && previous.Any(m => m.Round < 0 && HasStarted(m)))
                    throw new InvalidOperationException("Есть сыгранные матчи плей-офф. Сначала очистите их результаты.");
                return (next, names, places);
            }

            var ids = tournament.Teams.ToDictionary(t => t.Name, t => t.Id, StringComparer.OrdinalIgnoreCase);
            var ranked = pending ? groups : GroupResults(tournament, next).Values.Select(g => g.Rows.Select(r => ids[r.TeamName]).ToList()).ToList();
            int largestGroup = ranked.Select(g => g.Count).DefaultIfEmpty().Max();
            var existing = previous.Where(m => m.Round < 0).ToDictionary(m => m.Round);
            int round = 0;
            int number = previous.Select(m => m.MatchNumber ?? 0).DefaultIfEmpty().Max();

            Match Resolve(string label, Guid? home, Guid? away, int? place = null)
            {
                int slot = --round;
                names.Add(slot, label);
                if (place.HasValue) places.Add(slot, place.Value);
                existing.TryGetValue(slot, out var saved);
                if (!rebuild) return saved;
                if (saved != null && saved.Team1Id == home && saved.Team2Id == away)
                {
                    next.Add(saved);
                    return saved;
                }
                if (!home.HasValue || !away.HasValue) return null;
                var match = new Match
                {
                    Round = slot, Team1Id = home, Team2Id = away,
                    Team1 = teams[home.Value].Name, Team2 = teams[away.Value].Name,
                    MatchNumber = saved?.MatchNumber ?? ++number,
                    MatchDate = saved?.MatchDate, StartTime = saved?.StartTime,
                    Location = saved?.Location, Referee = saved?.Referee
                };
                next.Add(match);
                return match;
            }

            void BuildCup(List<Guid> seeds, int firstPlace, bool bronze)
            {
                if (seeds.Count < 2) return;
                // Стандартный порядок посева: 1–4, 2–3; при неполной сетке старшие сеяные получают пропуск.
                var order = new List<int> { 0, 1 };
                while (order.Count < seeds.Count)
                {
                    int size = order.Count * 2;
                    order = order.SelectMany(seed => new[] { seed, size - 1 - seed }).ToList();
                }
                var slots = order.Select(seed => (Active: seed < seeds.Count,
                    Winner: !pending && seed < seeds.Count ? (Guid?)seeds[seed] : null, Loser: (Guid?)null)).ToList();
                int column = 0;
                void AddCard(string title, int index, Guid? a, Guid? b, Match game, bool third = false)
                {
                    if (cards == null) return;
                    var winner = Winner(game);
                    cards.Add(new PlayoffCard
                    {
                        Cup = firstPlace, Column = column, Index = index, Title = title, Bronze = third,
                        Home = a.HasValue ? teams[a.Value].Name : null,
                        Away = b.HasValue ? teams[b.Value].Name : null,
                        Left = game?.Score?.Left.ToString(), Right = game?.Score?.Right.ToString(),
                        Number = game?.MatchNumber, Winner = !winner.HasValue ? 0 : winner == a ? 1 : 2
                    });
                }
                while (slots.Count > 1)
                {
                    bool final = slots.Count == 2;
                    string label = final ? firstPlace == 1 ? "Финал" : $"Матч за {firstPlace}-е место"
                        : firstPlace == 1 ? StageLabel(slots.Count) : $"Плей-офф за {firstPlace}-е место · {StageLabel(slots.Count)}";
                    if (final && bronze && seeds.Count >= 4)
                    {
                        var third = Resolve("Матч за 3-е место", slots[0].Loser, slots[1].Loser, 3);
                        AddCard("За 3-е место", 0, slots[0].Loser, slots[1].Loser, third, true);
                    }

                    var following = new List<(bool Active, Guid? Winner, Guid? Loser)>();
                    for (int i = 0; i < slots.Count; i += 2)
                    {
                        var left = slots[i];
                        var right = slots[i + 1];
                        if (!left.Active || !right.Active)
                        {
                            following.Add(left.Active ? left : right);
                            continue;
                        }
                        var match = Resolve(label, left.Winner, right.Winner, final ? (int?)firstPlace : null);
                        AddCard(label, i / 2, left.Winner, right.Winner, match);
                        following.Add((true, Winner(match), Loser(match)));
                    }
                    column++;
                    slots = following;
                }
            }

            var main = Enumerable.Range(0, Math.Max(0, Math.Min(plan.Qualifiers, largestGroup)))
                .SelectMany(rank => ranked.Where(g => g.Count > rank).Select(g => g[rank])).ToList();
            BuildCup(main, 1, plan.Bronze);
            int placeNumber = main.Count + 1;
            for (int rank = Math.Max(0, plan.Qualifiers); rank < largestGroup && rank - plan.Qualifiers < plan.ClassificationRanks; rank++)
            {
                var seeds = ranked.Where(g => g.Count > rank).Select(g => g[rank]).ToList();
                BuildCup(seeds, placeNumber, false);
                placeNumber += seeds.Count;
            }

            if (rebuild && existing.Values.Any(m => HasStarted(m) && !next.Any(n => n.Id == m.Id)))
                throw new InvalidOperationException("Изменились пары плей-офф. Сначала очистите результаты затронутых матчей.");
            return (next, names, places);
        }

        private static string StageLabel(int slots) => slots == 4 ? "Полуфиналы" : $"1/{slots / 2} финала";
        private static bool IsFinishedMatch(Match match) => match.Status == "Сыгран" || match.Status == "Техническое поражение";
        private static bool HasResult(Match match) => IsFinishedMatch(match) && match.Score != null;
        private static bool HasStarted(Match match) => IsFinishedMatch(match) || match.Score != null || match.Status == "Идёт";

        private static Guid? Winner(Match match)
        {
            if (match == null || !HasResult(match)) return null;
            var score = match.Score;
            if (score.Left == score.Right) return null;
            return score.Left > score.Right ? match.Team1Id : match.Team2Id;
        }

        private static Guid? Loser(Match match)
        {
            var winner = Winner(match);
            return !winner.HasValue ? null : winner == match.Team1Id ? match.Team2Id : match.Team1Id;
        }
    }
}
