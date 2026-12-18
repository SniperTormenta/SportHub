// Services/Results/ResultsProviderFactory.cs
using SportHubBase.Interfaces;
using SportHubBase.Models;
using SportHubBase.Services.Result;
using SportHubBase.Services.Results.Data;
using SportHubBase.Services.Scheduling.Swiss;
using SportHubBase.Services.Scheduling;
using System.Collections.ObjectModel;
using System.Linq;

namespace SportHubBase.Services.Results
{
    public class ResultsProviderFactory : IResultsProviderFactory
    {
        private readonly ITiebreakerCalculator _tiebreakerCalculator;
        private readonly IPlayedMatchesService _playedMatchesService;

        public ResultsProviderFactory(ITiebreakerCalculator tiebreakerCalculator, IPlayedMatchesService playedMatchesService)
        {
            _tiebreakerCalculator = tiebreakerCalculator;
            _playedMatchesService = playedMatchesService;
        }

        public IResultsProvider GetProvider(Tournament tournament)
        {
            if (tournament == null)
                return new StubResultsProvider("Неизвестно");

            if (GroupPlayoffFormat.AppliesTo(tournament))
                return new GroupPlayoffResultsProvider();

            var typeLower = tournament.Type?.ToLowerInvariant() ?? "";

            if (typeLower.Contains("кругов") || typeLower == "круговой")
                return new RoundRobinResultsProvider();

            if (typeLower.Contains("олимп") || typeLower.Contains("плей-офф"))
                return new OlympicResultsProvider();   

            if (typeLower.Contains("швейцарск") || typeLower == "швейцарская система")
                return new SwissResultsProvider(_tiebreakerCalculator, _playedMatchesService);

            return new StubResultsProvider(tournament.Type);
        }
    }

    internal sealed class GroupPlayoffResultsProvider : IResultsProvider
    {
        public string Name => GroupPlayoffFormat.Type;

        public ResultsData ComputeResults(Tournament tournament, ObservableCollection<Match> schedule)
        {
            TournamentIntegrityService.Normalize(tournament, schedule);
            GroupPlayoffFormat.UpgradeLegacy(tournament);
            var teams = tournament.Teams.ToDictionary(t => t.Id);
            return new MultiStageResultsData
            {
                SportType = tournament.SportType,
                StatusMessage = tournament.Bracket?.GroupStage == null ? "Группы ещё не сформированы." : null,
                Cards = GroupPlayoffFormat.Preview(tournament),
                Groups = GroupPlayoffFormat.GroupResults(tournament, schedule),
                Placements = GroupPlayoffFormat.Placements(tournament, tournament.Matches).OrderBy(p => p.Key)
                    .Select(p => new ResultRow { Place = p.Key, TeamName = teams[p.Value].Name }).ToList()
            };
        }
    }

    internal class StubResultsProvider : IResultsProvider
    {
        private readonly string _type;
        public string Name => $"Заглушка: {_type}";

        public StubResultsProvider(string type)
        {
            _type = type;
        }

        public ResultsData ComputeResults(Tournament tournament, ObservableCollection<Match> schedule)
        {
            // Возвращаем пустую структуру с сообщением
            // В зависимости от типа можно вернуть разные заглушки (Olympic, Swiss)
            // Но пока просто базовый с сообщением
            
            // Здесь нужен какой-то конкретный класс, так как ResultsData абстрактный.
            // Можно использовать MultiStageResultsData как "общий" или создать специальный GenericResultsData.
            // Используем наиболее подходящий по названию или просто RoundRobin с сообщением.
            if (string.Equals(_type, "Плей-офф", System.StringComparison.OrdinalIgnoreCase))
                return new OlympicBracketResultsData { StatusMessage = "Сетка плей-офф в разработке." };

            if (string.Equals(_type, "Швейцарка", System.StringComparison.OrdinalIgnoreCase))
                return new SwissResultsData { StatusMessage = "Швейцарская система в разработке." };

            return new RoundRobinResultsData { StatusMessage = $"Тип \"{_type}\" пока не поддерживается." };
        }
    }


}
