using SportHubBase.Models;
using SportHubBase.Interfaces;
using System.Collections.Generic;
using System.Linq;

namespace SportHubBase.Services.Results.Data
{
    public sealed class PlayoffCard
    {
        public int Cup, Column, Index;
        public string Title, Home, Away, Left, Right;
        public int Winner;
        public bool Bronze;
        public int? Number;
    }

    public class MultiStageResultsData : ResultsData
    {
        public int SectionIndex { get; set; }
        public int CupIndex { get; set; }
        public int GroupIndex { get; set; }
        public List<PlayoffCard> Cards { get; set; }
        public Dictionary<string, List<PlayoffCard>> Cups
        {
            get
            {
                var choices = new Dictionary<string, List<PlayoffCard>>();
                var groups = Cards.GroupBy(c => c.Cup).OrderBy(g => g.Key).ToList();
                if (groups.Count == 0) choices.Add("Плей-офф", Cards);
                if (groups.Count > 1) choices.Add("Все сетки", Cards);
                for (int i = 0; i < groups.Count; i++)
                {
                    var cup = groups[i];
                    choices.Add($"Плей-офф {i + 1} · за {cup.Key}-е место", cup.ToList());
                }
                return choices;
            }
        }

        public MultiStageResultsData ForPreview() => (MultiStageResultsData)MemberwiseClone();
        public Dictionary<string, RoundRobinResultsData> Groups { get; set; }
        public List<ResultRow> Placements { get; set; }

        public override void ExportToExcel(IExcelService excelService, string tournamentName, string filePath)
        {
            excelService.ExportGroupResults(tournamentName,
                Groups.ToDictionary(g => g.Key, g => (IEnumerable<ResultRow>)g.Value.Rows), Placements, filePath);
        }
    }
}
