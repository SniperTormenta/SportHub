using SportHubBase.Models;
using SportHubBase.Interfaces;
using System.Collections.Generic;
using System.Linq;

namespace SportHubBase.Services.Results.Data
{
    public class MultiStageResultsData : ResultsData
    {
        public Dictionary<string, RoundRobinResultsData> Groups { get; set; }
        public List<ResultRow> Placements { get; set; }

        public override void ExportToExcel(IExcelService excelService, string tournamentName, string filePath)
        {
            excelService.ExportGroupResults(tournamentName,
                Groups.ToDictionary(g => g.Key, g => (IEnumerable<ResultRow>)g.Value.Rows), Placements, filePath);
        }
    }
}
