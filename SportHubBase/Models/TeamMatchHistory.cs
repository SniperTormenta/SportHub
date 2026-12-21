using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace SportHubBase.Models
{
    [JsonObject(MemberSerialization.OptIn)]
    public class TeamMatchHistory
    {
        public string TeamName { get; set; }
        public string Form { get; set; } // W L L W L
        public string PlayedForm { get; set; }
        public int Games { get; set; }
        public int Wins { get; set; }
        public int Losses { get; set; }
        public double WinRate => Games == 0 ? 0 : (double)Wins / Games;
    }
}
