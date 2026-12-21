using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Microsoft.Data.Sqlite;
using SportHubBase.Models;
using SportHubBase.Services;
using SportHubBase.Services.Export;
using SportHubBase.Services.Results;
using SportHubBase.Services.Results.Data;
using SportHubBase.Services.Scheduling;
using SportHubBase.Services.Scheduling.Swiss;
using SportHubBase.Services.Statistics;
using SportHubBase.ViewModels;

internal static class Program
{
    private static int _passed;
    private static readonly string TestDirectory = Path.Combine(Path.GetTempPath(), "SportHubTests-" + Guid.NewGuid().ToString("N"));
    [STAThread]
    private static int Main()
    {
        try
        {
            Run("Круговой: все пары, чётное/нечётное число команд", RoundRobin);
            Run("Круговой: команда с названием Выходной", ReservedName);
            Run("Группы и плей-офф: жребий, переходы и повторное открытие", GroupPlayoff);
            Run("Группы и плей-офф: нечётный состав, новые команды и пропуски в сетке", FlexibleGroupPlayoff);
            Run("Счёт: отрицательные, неполные и переполненные значения", Scores);
            Run("Результаты: победа, ничья, техническое поражение", Results);
            Run("Изменение счёта: одно уведомление и очистка старого формата", ScoreEditing);
            Run("Удаление сетов не оставляет старый счёт", ClearSets);
            Run("Детали матча: техпоражение и перенумерация сетов", MatchDetails);
            Run("Швейцарка: полный цикл без повторов", Swiss);
            Run("Швейцарка: нечётный состав и пропуски тура", SwissOdd);
            Run("Швейцарка: возврат из тупика", SwissBacktracking);
            Run("SQLite: конфликт двух копий, откат, переименование", Storage);
            Run("SQLite: совместимость старой схемы", Migration);
            Run("SQLite: резервная копия и восстановление", Backup);
            Run("Кэш: серверная версия сохраняется без локального инкремента", Cache);
            Run("Главное окно: список из кэша без сетевых подключений", CachedTournamentList);
            Run("Операции: неудачный импорт восстанавливает модель", ImportRollback);
            Run("Экспорт: идентификаторы участников и отсутствие реквизитов", Export);
            Run("Восстановление: отложенное применение копии", Restore);
            Run("Плей-офф: числовой счёт и продвижение победителя", Bracket);
            Run("Волейбол: FIVB, победа 3:2 и 3:0", Volleyball);
            Run("Статистика: сыгранные матчи, BYE, среднее, MVP и форма", VolleyballStatistics);
            Run("Удаление: устаревшая версия не удаляет турнир", DeleteConflict);
            Run("Кэш: ошибка удалённого удаления сохраняет локальную копию", FailedRemoteDelete);
            Run("Восстановление: посторонняя база отклоняется", InvalidBackup);
            Run("Загрузка швейцарки не удаляет проведённые туры", LoadSwiss);
            Run("Круговое расписание сохраняет счёт при смене сторон", ReverseSchedule);
            Run("Снятие команды: матчи, таблица и сохранение расписания после загрузки", RemoveTeam);
            Run("Снятие команды: конфликт откатывает модель", RemoveTeamRollback);
            Run("Снятие команды: сетка не перестраивается при загрузке", RemoveBracketTeam);
            Run("Генерация тура: конфликт сохраняет предыдущую модель", RoundRollback);
            Run("SQLite: одновременная запись двух клиентов", ConcurrentSqlite);
            Run("Запуск: проверка настоящего контейнера приложения", Composition);
            Run("GitHub: версии тегов и выбор архива", UpdateVersions);
            Run("GitHub: отсутствие архива и отклонение посторонней ссылки", UpdateLinks);
            Run("GitHub: черновики и предварительные релизы", UpdateUnpublished);
            Run("HTTPS: адрес без реквизитов и запрет открытого HTTP", HttpAddress);
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPORTHUB_TEST_API")))
                Run("HTTPS/PostgreSQL: чтение, вход, сохранение, конфликт и выход", HttpIntegration);
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("SPORTHUB_TEST_SQL_SERVER")))
                Run("SQL Server: схема, конфликт, откат и идентификаторы", SqlServer);
            else Console.WriteLine("SKIP: SQL Server — не задан SPORTHUB_TEST_SQL_SERVER.");
            Console.WriteLine("Проверок пройдено: " + _passed);
            return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally
        {
            SqliteConnection.ClearAllPools();
            var fullPath = Path.GetFullPath(TestDirectory);
            if (fullPath.StartsWith(Path.GetFullPath(Path.GetTempPath()), StringComparison.OrdinalIgnoreCase)
                && Path.GetFileName(fullPath).StartsWith("SportHubTests-", StringComparison.Ordinal) && Directory.Exists(fullPath))
                Directory.Delete(fullPath, true);
        }
    }
    private static void Run(string name, Action test) { test(); _passed++; Console.WriteLine("OK: " + name); }
    private static void HttpAddress()
    {
        Check(HttpTournamentStorageService.NormalizeAddress("https://example.org/sporthub/api/") == "https://example.org/sporthub/api");
        foreach (var address in new[] { "http://example.org", "https://user:password@example.org", "https://example.org?token=secret", "https://example.org/#secret", "not-a-url" })
            Throws<InvalidOperationException>(() => HttpTournamentStorageService.NormalizeAddress(address));
    }
    private static void HttpIntegration()
    {
        var address = Environment.GetEnvironmentVariable("SPORTHUB_TEST_API");
        var id = Guid.Parse(Environment.GetEnvironmentVariable("SPORTHUB_TEST_TOURNAMENT"));
        var http = new HttpTournamentStorageService();
        Check(http.GetRemoteTournamentsList(address).Any(t => t.Id == id));
        var first = http.GetTournamentById(id, address);
        var stale = http.GetTournamentById(id, address);
        first.ServerAddress = stale.ServerAddress = address;
        Check(first.Teams.Count == 11 && first.Matches.Count == 55);
        Check(first.OrganizerPasswordHash == null);
        Throws<InvalidOperationException>(() => http.UpdateTournament(first));
        var created = Tournament(2);
        created.Name = "Создание через HTTPS — тест";
        created.ServerAddress = address;
        created.IsRemote = true;
        http.CreateTournament(created, Environment.GetEnvironmentVariable("SPORTHUB_TEST_LOGIN"), Environment.GetEnvironmentVariable("SPORTHUB_TEST_PASSWORD"));
        Check(created.Revision == 0 && http.IsUnlocked(created));
        Check(new HttpTournamentStorageService().IsUnlocked(created));
        var loadedCreated = http.GetTournamentById(created.Id, address);
        Check(loadedCreated.Teams.Count == 2 && loadedCreated.Name == created.Name);
        http.DeleteTournament(created);
        http.Lock(created);
        http.Unlock(first, Environment.GetEnvironmentVariable("SPORTHUB_TEST_LOGIN"), Environment.GetEnvironmentVariable("SPORTHUB_TEST_PASSWORD"), true);
        Check(http.IsUnlocked(first));
        var restarted = new HttpTournamentStorageService();
        Check(restarted.IsUnlocked(first));
        var revision = first.Revision;
        first.Name += " — интеграционная проверка";
        http.UpdateTournament(first);
        Check(first.Revision == revision + 1);
        var saved = http.GetTournamentById(id, address);
        Check(saved.Name == first.Name && saved.Matches.Count == 55 && saved.Teams.Count == 11);
        Check(saved.Matches.Select(m => m.Id).SequenceEqual(first.Matches.Select(m => m.Id)));
        Throws<StorageConflictException>(() => http.UpdateTournament(stale));
        restarted.Lock(first);
        Check(!new HttpTournamentStorageService().IsUnlocked(first));
        Throws<InvalidOperationException>(() => http.UpdateTournament(first));
    }
    private static void Check(bool condition) { if (!condition) throw new Exception("Проверка не пройдена."); }
    private static void Throws<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new Exception("Ожидалось исключение " + typeof(T).Name);
    }
    private static Tournament Tournament(int count = 4) => new Tournament { Name = "Тест", Type = "Круговой", SportType = "Футбол",
        Teams = Enumerable.Range(1, count).Select(i => new Team { Name = "Команда " + i, InitialSeed = i }).ToList() };
    private static void RoundRobin()
    {
        for (int count = 2; count <= 17; count++)
        {
            var t = Tournament(count);
            var matches = new RoundRobinBergerScheduleStrategy().GenerateSchedule(t.Teams).ToList();
            Check(matches.Count == count * (count - 1) / 2);
            Check(matches.All(m => m.Team1Id.HasValue && m.Team2Id.HasValue && m.Team1Id != m.Team2Id));
            Check(matches.Select(Key).Distinct().Count() == matches.Count);
            Check(matches.GroupBy(m => m.Round).All(r => r.SelectMany(m => new[] { m.Team1Id, m.Team2Id }).Distinct().Count() == r.Count() * 2));
        }
    }
    private static string Key(Match m) => string.Join("/", new[] { m.Team1Id.ToString(), m.Team2Id.ToString() }.OrderBy(x => x));
    private static void ReservedName()
    {
        var t = Tournament(3); t.Teams[0].Name = "Выходной";
        Check(new RoundRobinBergerScheduleStrategy().GenerateSchedule(t.Teams).Count() == 3);
    }
    private static void Scores()
    {
        Check(ScorePair.Parse(" 2 : 1 ").Left == 2);
        foreach (var score in new[] { "-1:2", "1:", "1:2:3", "2147483648:0", "x:1" }) Check(ScorePair.Parse(score) == null);
        Throws<ArgumentException>(() => new ScorePair(-1, 0));
    }
    private static void Results()
    {
        var t = Tournament(3);
        t.Matches = new List<Match> { Played(t, 0, 1, "2", "0"), Played(t, 0, 2, "1", "1"), Played(t, 1, 2, "0", "3") };
        t.Matches[2].Status = "Техническое поражение";
        var rows = ((RoundRobinResultsData)new RoundRobinResultsProvider().ComputeResults(t, new ObservableCollection<Match>(t.Matches))).Rows;
        var first = rows.Single(r => r.TeamName == t.Teams[0].Name);
        Check(first.Points == 4 && first.Wins == 1 && first.Draws == 1 && first.Losses == 0);
        Check(rows.Sum(r => r.Wins) == rows.Sum(r => r.Losses));
        Check(rows.Sum(r => r.Draws) == 2);
    }
    private static Match Played(Tournament t, int a, int b, string left = "1", string right = "0", int round = 1) => new Match {
        Team1Id = t.Teams[a].Id, Team2Id = t.Teams[b].Id, Team1 = t.Teams[a].Name, Team2 = t.Teams[b].Name,
        Team1QuickScore = left, Team2QuickScore = right, Status = "Сыгран", Round = round };
    private static void ScoreEditing()
    {
        var m = new Match { SetsScore = "3:0" };
        int notifications = 0; m.PropertyChanged += (s, e) => notifications++;
        var edit = new SimpleScoreEditContext(m) { Team1QuickScore = "1", Team2QuickScore = "2" };
        edit.ApplyChanges();
        Check(notifications == 1 && m.Score.Left == 1 && m.Score.Right == 2 && m.Status == "Сыгран");
        edit.Team1QuickScore = "-1";
        Throws<ArgumentException>(() => edit.ApplyChanges());
        Check(m.Team1QuickScore == "1");
    }
    private static void MatchDetails()
    {
        var m = new Match
        {
            Team1 = "Сокол", Team2 = "Волна", Status = "Техническое поражение",
            SetsScore = "3:0", SetsBySet = "21:0;21:0;21:0"
        };
        var edit = new SetScoreEditContext(m);
        Check(edit.IsTechnicalDefeatVisible && edit.TechnicalDefeatTeam == m.Team2);
        Check(edit.TotalScoreLeft == "63" && edit.TotalScoreRight == "0");
        var last = edit.SetsList.Last();
        bool renumbered = false;
        last.PropertyChanged += (_, e) => renumbered |= e.PropertyName == nameof(SetScore.Number);
        edit.RemoveSetCommand.Execute(edit.SetsList[0]);
        Check(renumbered && last.Number == 2 && edit.HeaderScore1 == "2");
        Check(m.SetsBySet == "21:0;21:0;21:0");
        edit.CancelTechnicalDefeatCommand.Execute(null);
        Check(!edit.IsTechnicalDefeatVisible && !edit.HasSets);
    }

    private static void ClearSets()
    {
        var m = new Match { SetsBySet = "25:10", SetsScore = "1:0", Team1QuickScore = "1", Team2QuickScore = "0" };
        var edit = new SetScoreEditContext(m); edit.SetsList.Clear(); edit.ApplyChanges();
        Check(m.Score == null && string.IsNullOrEmpty(m.SetsBySet));
    }
    private static SwissScheduleStrategy SwissStrategy() => new SwissScheduleStrategy(new TiebreakerCalculator(new StatisticsCalculatorFactory()), new PlayedMatchesService());
    private static void Swiss()
    {
        var t = Tournament(6); var strategy = SwissStrategy();
        for (int round = 1; round <= 5; round++)
        {
            var matches = strategy.GenerateNextRound(t, round).ToList();
            Check(matches.Count == 3);
            foreach (var m in matches) { m.Status = "Сыгран"; m.Team1QuickScore = "1"; m.Team2QuickScore = "0"; }
            t.Matches.AddRange(matches);
        }
        Check(t.Matches.Select(Key).Distinct().Count() == 15);
        Throws<InvalidOperationException>(() => strategy.GenerateNextRound(t, 6).ToList());
    }
    private static void SwissOdd()
    {
        var t = Tournament(5); var strategy = SwissStrategy();
        for (int round = 1; round <= 3; round++)
        {
            var matches = strategy.GenerateNextRound(t, round).ToList();
            Check(matches.Count == 3 && matches.Count(m => m.IsBye) == 1);
            foreach (var m in matches) { m.Status = "Сыгран"; m.Team1QuickScore = "1"; m.Team2QuickScore = "0"; }
            t.Matches.AddRange(matches);
        }
        Check(t.Matches.Where(m => m.IsBye).Select(m => m.Team1Id).Distinct().Count() == 3);
    }
    private static void SwissBacktracking()
    {
        // Допустимые пары AB, AC, BD. Выбор AB ведёт в тупик CD; решение AC + BD существует.
        var t = Tournament(4);
        t.Matches.Add(Played(t, 0, 3)); t.Matches.Add(Played(t, 1, 2)); t.Matches.Add(Played(t, 2, 3));
        var matches = SwissStrategy().GenerateNextRound(t, 2).ToList();
        Check(matches.Count == 2 && !matches.Any(m => t.Matches.Any(old => Key(old) == Key(m))));
    }
    private static SqliteDatabaseService Database() => new SqliteDatabaseService(Path.Combine(TestDirectory, Guid.NewGuid().ToString("N"), "sporthub.db"));
    private static void Storage()
    {
        var db = Database(); var store = new SqliteStorageService(db); var t = Tournament();
        t.Matches.Add(Played(t, 0, 1)); store.CreateTournament(t);
        var first = store.GetTournamentById(t.Id); var stale = store.GetTournamentById(t.Id);
        first.Teams.Add(new Team { Name = "Новая команда" }); store.UpdateTournament(first);
        stale.Name = "Устаревшая запись";
        Throws<StorageConflictException>(() => store.UpdateTournament(stale));
        Check(store.GetTournamentById(t.Id).Teams.Count == 5 && stale.Revision == 1);
        first.Teams[0].Name = "Новое имя"; store.UpdateTournament(first);
        var loaded = store.GetTournamentById(t.Id);
        Check(loaded.Matches[0].Team1 == "Новое имя" && loaded.Matches[0].Team1Id == first.Teams[0].Id);
        store.DeleteTournament(t.Id);
        Throws<StorageConflictException>(() => store.UpdateTournament(first));
    }
    private static void Migration()
    {
        var db = Database(); var store = new SqliteStorageService(db); var t = Tournament(); store.CreateTournament(t);
        using (var c = new SqliteConnection(db.GetConnectionString()))
        {
            c.Open(); using (var cmd = c.CreateCommand()) { cmd.CommandText = "ALTER TABLE Tournaments DROP COLUMN Revision; ALTER TABLE Matches DROP COLUMN Team1Id; ALTER TABLE Matches DROP COLUMN Team2Id;"; cmd.ExecuteNonQuery(); }
        }
        var migrated = new SqliteDatabaseService(db.DatabasePath);
        var loaded = new SqliteStorageService(migrated).GetTournamentById(t.Id);
        Check(loaded != null && loaded.Revision == 0 && Directory.GetFiles(migrated.Backups.BackupDirectory).Length > 0);
    }
    private static void Backup()
    {
        var db = Database(); var store = new SqliteStorageService(db); var t = Tournament(); store.CreateTournament(t);
        string backup = db.Backups.CreateBackup(true);
        t.Name = "Изменён"; store.UpdateTournament(t);
        string restoredPath = Path.Combine(Path.GetDirectoryName(db.DatabasePath), "restored.db");
        DatabaseBackupService.CopyDatabase(backup, restoredPath);
        Check(new SqliteStorageService(new SqliteDatabaseService(restoredPath)).GetTournamentById(t.Id).Name == "Тест");
        Throws<ArgumentException>(() => DatabaseBackupService.CopyDatabase(backup, backup));
    }
    private static void Cache()
    {
        var db = Database(); var local = new SqliteStorageService(db); var t = Tournament(); t.IsRemote = true; t.Revision = 42;
        local.CacheTournament(t);
        Check(t.Revision == 42 && local.GetTournamentById(t.Id).Revision == 42);
        t.Revision = 43; local.CacheTournament(t);
        Check(local.GetTournamentById(t.Id).Revision == 43);
    }
    private static void ImportRollback()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(); store.CreateTournament(t);
        var stale = store.GetTournamentById(t.Id); t.Name = "Новее"; store.UpdateTournament(t);
        var previous = stale.Teams;
        Throws<StorageConflictException>(() => new TournamentOperationsService(store).ReplaceTeams(stale, new List<Team> { new Team { Name = "Импорт" } }));
        Check(ReferenceEquals(previous, stale.Teams));
    }
    private static void Export()
    {
        var t = Tournament(); t.Matches.Add(Played(t, 0, 1)); t.OrganizerPasswordHash = "TEST_HASH_DO_NOT_EXPORT";
        var service = new TournamentJsonExportService();
        var model = service.BuildExportModel(t, null, null);
        Check(model.Matches[0].Team1Id == t.Teams[0].Id);
        Check(!service.ExportToJsonString(t, null, null).Contains("TEST_HASH_DO_NOT_EXPORT"));
    }
    private static void Restore()
    {
        var db = Database(); var store = new SqliteStorageService(db); var t = Tournament(); store.CreateTournament(t);
        var backup = db.Backups.CreateBackup(true);
        t.Name = "После копии"; store.UpdateTournament(t);
        db.Backups.StageRestore(backup);
        Check(store.GetTournamentById(t.Id).Name == "После копии");
        var restored = new SqliteStorageService(new SqliteDatabaseService(db.DatabasePath));
        Check(restored.GetTournamentById(t.Id).Name == "Тест");
    }
    private static void Bracket()
    {
        var t = Tournament(); var next = new BracketMatch();
        var match = new BracketMatch { Team1 = t.Teams[0], Team2 = t.Teams[1], NextMatch = next, IsTeam1InNext = true };
        match.ApplyScore("3", "1"); match.TryAdvance();
        Check(match.Winner.Id == t.Teams[0].Id && next.Team1.Id == t.Teams[0].Id);
        Throws<ArgumentException>(() => match.ApplyScore("-1", "0"));
    }
    private static void SqlServer()
    {
        string server = Environment.GetEnvironmentVariable("SPORTHUB_TEST_SQL_SERVER");
        string database = "SportHubTests_" + Guid.NewGuid().ToString("N");
        var master = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder { DataSource = server, InitialCatalog = "master", IntegratedSecurity = true, TrustServerCertificate = true };
        using (var connection = new Microsoft.Data.SqlClient.SqlConnection(master.ConnectionString))
        {
            connection.Open();
            using (var command = connection.CreateCommand()) { command.CommandText = "CREATE DATABASE [" + database + "]"; command.ExecuteNonQuery(); }
            try
            {
                var config = new Microsoft.Data.SqlClient.SqlConnectionStringBuilder(master.ConnectionString) { InitialCatalog = database };
                var store = new SqlServerStorageService(new SqlServerDatabaseService());
                var t = Tournament(); t.ServerAddress = config.ConnectionString; t.Matches.Add(Played(t, 0, 1));
                store.CreateTournament(t);
                var first = store.GetTournamentById(t.Id, t.ServerAddress);
                var stale = store.GetTournamentById(t.Id, t.ServerAddress);
                first.Teams.Add(new Team { Name = "Новая команда" }); store.UpdateTournament(first);
                stale.Teams.Clear(); stale.Matches.Clear();
                Throws<StorageConflictException>(() => store.UpdateTournament(stale));
                var saved = store.GetTournamentById(t.Id, t.ServerAddress);
                Check(saved.Teams.Count == 5 && saved.Matches.Count == 1 && saved.Revision == 2);
                Check(saved.Matches[0].Team1Id == t.Teams[0].Id);
                Concurrent(() => store.GetTournamentById(t.Id, t.ServerAddress), item => store.UpdateTournament(item));
            }
            finally
            {
                Microsoft.Data.SqlClient.SqlConnection.ClearAllPools();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = "ALTER DATABASE [" + database + "] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [" + database + "]";
                    command.ExecuteNonQuery();
                }
            }
        }
    }
    private static void Volleyball()
    {
        var t = Tournament(3); t.SportType = "Волейбол"; t.ScoringSystem = "FIVB";
        t.Matches = new List<Match> { Played(t, 0, 1, "3", "2"), Played(t, 0, 2, "3", "0") };
        var rows = ((RoundRobinResultsData)new RoundRobinResultsProvider().ComputeResults(t, new ObservableCollection<Match>(t.Matches))).Rows;
        Check(rows.Single(r => r.TeamName == t.Teams[0].Name).Points == 5);
        Check(rows.Single(r => r.TeamName == t.Teams[1].Name).Points == 1);
    }
    private static void DeleteConflict()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(); store.CreateTournament(t);
        var stale = store.GetTournamentById(t.Id); t.Name = "Новее"; store.UpdateTournament(t);
        Throws<StorageConflictException>(() => new TournamentOperationsService(store).Delete(stale));
        Check(store.GetTournamentById(t.Id).Name == "Новее");
    }
    private static void CachedTournamentList()
    {
        var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
            var sqlite = new SqliteStorageService(Database());
            var local = Tournament();
            sqlite.CreateTournament(local);
            var remote = Tournament();
            remote.IsRemote = true;
            remote.IsOrganizerRemembered = true;
            remote.ServerAddress = "https://127.0.0.1:" + port + "/sporthub/api";
            remote.Revision = 42;
            sqlite.CacheTournament(remote);
            var sqlRemote = Tournament();
            sqlRemote.IsRemote = true;
            sqlRemote.ServerAddress = "Server=127.0.0.1," + port + ";Connect Timeout=1;";
            sqlite.CacheTournament(sqlRemote);
            var storage = new DynamicStorageService(sqlite, new SqlServerStorageService(new SqlServerDatabaseService()));

            // Повторная загрузка соответствует обновлению списка после закрытия окна.
            for (int i = 0; i < 2; i++)
            {
                var list = storage.LoadTournaments();
                Check(list.Count == 3);
                var cached = list.Single(t => t.Id == remote.Id);
                Check(cached.IsOfflineCache && cached.Revision == 42);
                Check(cached.Teams.Count == remote.Teams.Count && cached.Name == remote.Name);
                Check(!storage.IsTournamentEditable(cached));
                Throws<InvalidOperationException>(() => storage.UpdateTournament(cached));
                Check(list.Single(t => t.Id == sqlRemote.Id).IsOfflineCache);
                Check(!list.Single(t => t.Id == local.Id).IsOfflineCache);
                Check(!listener.Pending());
            }
            Check(sqlite.GetTournamentById(remote.Id).Revision == 42);
        }
        finally { listener.Stop(); }
    }
    private static void VolleyballStatistics()
    {
        var t = Tournament(2);
        t.Teams[0].Players.Add(new Player { Name = "Иван" });
        t.Teams[1].Players.Add(new Player { Name = null });
        var matches = new ObservableCollection<Match>();
        foreach (var status in new[] { "Сыгран", "Сыгран", "Сыгран", "Не сыгран", "Техническое поражение", "Сыгран" })
            matches.Add(new Match { Team1Id = t.Teams[0].Id, Team2Id = t.Teams[1].Id,
                Team1 = "Старое название", Team2 = t.Teams[1].Name, Status = status,
                MatchNumber = matches.Count + 1, SetsScore = "3 : 2", Mvp = " Иван " });
        matches[0].TotalScore = "100:90";
        matches[1].TotalScore = "-5:10";
        matches[1].Mvp = "иван";
        matches[2].SetsScore = null;
        matches[2].Team1QuickScore = "2"; matches[2].Team2QuickScore = "3";
        matches[2].Mvp = "—";
        matches[3].TotalScore = "1000:1000";
        matches[4].TotalScore = "75:0";
        matches[4].SetsScore = "3:0";
        matches[5].IsBye = true; matches[5].Team2 = "BYE";
        matches[5].TotalScore = "75:0";
        var rows = new[] { new ResultRow { TeamName = t.Teams[0].Name, Place = 1, Points = 7, Wins = 3 } };
        var calculator = new VolleyballStatisticsCalculator();
        var stats = calculator.Calculate(t, matches, rows);
        Check(stats.TotalMatches == 5 && stats.PlayedMatches == 4 && stats.RemainingMatches == 1);
        Check(stats.TechnicalDefeatsCount == 1 && stats.FiveSetMatches == 3);
        Check(stats.AvgGoals == 190 && stats.MostProductiveMatch.Contains("100:90"));
        Check(stats.TopMvps.Count == 1 && stats.TopMvps[0].Count == 2 && stats.TopMvps[0].TeamName == t.Teams[0].Name);
        Check(stats.LeaderForm == "W W L W" && stats.LastMatches.Count == 2);
        Check(stats.TotalBalls == 190 && stats.TotalSets == 15 && stats.StraightWins == 0);
        var first = stats.LastMatches.Single(row => row.TeamName == t.Teams[0].Name);
        Check(first.Games == 3 && first.Wins == 2 && first.Losses == 1 && first.PlayedForm == "W W L");
        Check(first.WinRate == 2d / 3 && stats.MostProductiveMatch.Contains(t.Teams[0].Name));
        Check(calculator.Calculate(t, new ObservableCollection<Match>(), new[] { new ResultRow { Place = 1, TeamName = "Без матчей" } }).LeaderName == "—");
        matches[0].TotalScore = int.MaxValue + ":" + int.MaxValue;
        Check(calculator.Calculate(t, matches, rows).AvgGoals == 4294967294d);
        var cup = Tournament(10);
        var games = new ObservableCollection<Match>
        {
            new Match { Team1 = cup.Teams[0].Name, Team2 = cup.Teams[9].Name, Status = "Сыгран",
                SetsScore = "0:2", SetsBySet = "23:25;30:32" },
            new Match { Team1 = cup.Teams[0].Name, Team2 = "BYE", Status = "Сыгран", SetsScore = "2:0" },
            new Match { Team1 = cup.Teams[0].Name, Team2 = cup.Teams[9].Name, Status = "Идёт", SetsBySet = "40:42" }
        };
        var shortFormat = calculator.Calculate(cup, games, null);
        Check(shortFormat.LastMatches.Count == 10 && shortFormat.TotalSets == 2 && shortFormat.StraightWins == 1);
        Check(shortFormat.ClosestSet.Contains("сет 2 · 30:32") && shortFormat.TotalBalls == null);
        Check(shortFormat.LastMatches.Single(row => row.TeamName == cup.Teams[9].Name).WinRate == 1);
        Check(!new FootballStatisticsCalculator().Calculate(t, matches, rows).IsSupported);
    }
    private static void FailedRemoteDelete()
    {
        var sqlite = new SqliteStorageService(Database()); var t = Tournament();
        t.IsRemote = true; t.ServerAddress = "Server=invalid;UnknownOption=value;"; t.IsOrganizerRemembered = true;
        sqlite.CacheTournament(t);
        var dynamicStorage = new DynamicStorageService(sqlite, new SqlServerStorageService(new SqlServerDatabaseService()));
        Throws<InvalidOperationException>(() => dynamicStorage.DeleteTournament(t));
        Check(sqlite.GetTournamentById(t.Id) != null);
    }
    private static void InvalidBackup()
    {
        var db = Database(); var path = Path.Combine(Path.GetDirectoryName(db.DatabasePath), "foreign.db");
        using (var c = new SqliteConnection("Data Source=" + path)) { c.Open(); }
        Throws<ArgumentException>(() => db.Backups.StageRestore(path));
        Check(!File.Exists(Path.Combine(Path.GetDirectoryName(db.DatabasePath), "pending-restore.db")));
    }
    private static void GroupPlayoff()
    {
        var storage = new SqliteStorageService(Database());
        var tournament = Tournament(8);
        tournament.Type = GroupPlayoffFormat.Type;
        var entrants = tournament.Teams.Select((team, index) => new { team.Id, Index = index })
            .ToDictionary(team => team.Id, team => team.Index);
        storage.CreateTournament(tournament);
        var factory = new ScheduleStrategyFactory(null, null);
        var operations = new TournamentOperationsService(storage);
        operations.DrawGroups(tournament, 2, 2, true, 1);
        var schedule = new ScheduleViewModel(tournament, storage, factory, new MatchService());
        var groups = schedule.Matches.GroupBy(m => m.Round).Select(g => g.ToList()).ToList();
        Check(groups.Count == 2 && groups.All(g => g.Count == 6));
        var groupIds = groups.Select(g => g.SelectMany(m => new[] { m.Team1Id.Value, m.Team2Id.Value })
            .Distinct().OrderBy(id => entrants[id]).ToList()).ToList();
        Check(groupIds.All(g => g.Count == 4) && !groupIds[0].Intersect(groupIds[1]).Any());
        Check(groups.All(g => g.Select(m => entrants[m.Team1Id.Value] < entrants[m.Team2Id.Value]
            ? (m.Team1Id, m.Team2Id) : (m.Team2Id, m.Team1Id)).Distinct().Count() == 6));

        var drawn = tournament.Matches.Select(m => m.Id).ToArray();
        long revision = tournament.Revision;
        tournament = storage.GetTournamentById(tournament.Id);
        new ScheduleViewModel(tournament, storage, factory, new MatchService()).LoadMatches();
        Check(tournament.Revision == revision && tournament.Matches.Select(m => m.Id).SequenceEqual(drawn));

        Match WithScore(Match match, string score)
        {
            return new Match
            {
                Id = match.Id, Round = match.Round, MatchNumber = match.MatchNumber,
                Team1Id = match.Team1Id, Team2Id = match.Team2Id, Team1 = match.Team1, Team2 = match.Team2,
                Status = "Сыгран", SetsScore = score
            };
        }

        operations.SaveStageMatch(tournament, WithScore(groups[1][0], "3:0"));
        foreach (var group in groups)
        {
            foreach (var match in group)
            {
                string score = entrants[match.Team1Id.Value] < entrants[match.Team2Id.Value] ? "3:0" : "0:3";
                operations.SaveStageMatch(tournament, WithScore(match, score));
            }
            if (group == groups[0]) Check(tournament.Matches.Count == 12);
        }

        var a = groupIds[0];
        var b = groupIds[1];
        var fifth = tournament.Matches.Single(m => m.Round == -5);
        var semi1 = tournament.Matches.Single(m => m.Round == -1);
        var semi2 = tournament.Matches.Single(m => m.Round == -2);
        Check(tournament.Matches.Count == 15 && fifth.Team1Id == a[2] && fifth.Team2Id == b[2]);
        Check(semi1.Team1Id == a[0] && semi1.Team2Id == b[1] && semi2.Team1Id == b[0] && semi2.Team2Id == a[1]);
        Throws<InvalidOperationException>(() => operations.Finish(tournament, DateTime.Now));
        Throws<InvalidOperationException>(() => operations.SaveStageMatch(tournament, WithScore(semi1, "2:2")));
        operations.SaveStageMatch(tournament, WithScore(semi1, "3:1"));
        Check(tournament.Matches.Count == 15);
        operations.SaveStageMatch(tournament, WithScore(semi2, "1:3"));
        var bronze = tournament.Matches.Single(m => m.Round == -3);
        var final = tournament.Matches.Single(m => m.Round == -4);
        Check(bronze.Team1Id == b[1] && bronze.Team2Id == b[0] && final.Team1Id == a[0] && final.Team2Id == a[1]);
        operations.SaveStageMatch(tournament, WithScore(final, "3:0"));
        var beforeCorrection = tournament.Matches;
        Throws<InvalidOperationException>(() => operations.SaveStageMatch(tournament, WithScore(semi1, "0:3")));
        Check(ReferenceEquals(beforeCorrection, tournament.Matches));
        operations.SaveStageMatch(tournament, WithScore(bronze, "0:3"));
        operations.SaveStageMatch(tournament, WithScore(fifth, "3:1"));

        tournament = storage.GetTournamentById(tournament.Id);
        Check(GroupPlayoffFormat.IsComplete(tournament) && tournament.Matches.Select(m => m.MatchNumber).Distinct().Count() == 17);
        var resultFactory = new ResultsProviderFactory(null, null);
        var result = (MultiStageResultsData)resultFactory.GetProvider(tournament)
            .ComputeResults(tournament, new ObservableCollection<Match>(tournament.Matches));
        Check(result.Groups.Count == 2 && result.Groups.Values.All(g => g.Rows.Count == 4) && result.Placements.Count == 6);
        Check(result.Cards.Count == 5 && result.Cards.Count(c => c.Bronze) == 1
            && result.Cards.All(c => c.Winner != 0 && c.Number.HasValue));
        var board = new SportHubBase.View.TournamentBracketControl { DataContext = result.Cards };
        board.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        Check(board.DesiredSize.Width > 500 && board.DesiredSize.Height > 400);
        Check(result.Cups.Values.Select(c => c.Count).SequenceEqual(new[] { 5, 4, 1 }));
        var preview = result.ForPreview();
        preview.CupIndex = 2;
        Check(result.CupIndex == 0);
        var exportWindow = new SportHubBase.View.ExportPreviewWindow(null,
            new SportHubBase.ViewModels.ExportPreviewViewModel("Кубок", "Результаты", preview,
                new SportHubBase.Services.Export.ImageEncoderStrategyFactory()));
        var single = (System.Windows.FrameworkElement)exportWindow.FindName("PreviewRoot");
        single.Measure(new System.Windows.Size(double.PositiveInfinity, double.PositiveInfinity));
        single.Arrange(new System.Windows.Rect(single.DesiredSize));
        single.UpdateLayout();
        Check(preview.CupIndex == 2);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)single.ActualWidth,
            (int)single.ActualHeight, 96, 96, System.Windows.Media.PixelFormats.Pbgra32);
        bitmap.Render(single);
        using (var png = new MemoryStream())
        {
            new SportHubBase.Services.Export.PngImageEncoderStrategy().Encode(bitmap, png);
            png.Position = 0;
            var image = System.Windows.Media.Imaging.BitmapFrame.Create(png);
            Check(image.PixelHeight > 120 && image.PixelHeight < board.DesiredSize.Height);
        }
        exportWindow.Close();
        Check(GroupPlayoffFormat.Placements(tournament, tournament.Matches).OrderBy(p => p.Key)
            .Select(p => p.Value).SequenceEqual(new[] { a[0], a[1], b[0], b[1], a[2], b[2] }));
        var export = new TournamentJsonExportService().BuildExportModel(tournament, result, null);
        Check(export.GroupStandings.Count == 2 && export.GroupStandings.Values.All(g => g.Count == 4) && export.Standings.Count == 6);
        string workbookPath = Path.Combine(TestDirectory, "groups.xlsx");
        result.ExportToExcel(new ExcelService(), tournament.Name, workbookPath);
        Check(File.Exists(workbookPath) && new FileInfo(workbookPath).Length > 0);
        operations.Finish(tournament, DateTime.Now);
        Check(storage.GetTournamentById(tournament.Id).Status == "Завершён");
    }

    private static void FlexibleGroupPlayoff()
    {
        var storage = new SqliteStorageService(Database());
        var tournament = Tournament(9);
        tournament.Type = GroupPlayoffFormat.Type;
        storage.CreateTournament(tournament);
        var operations = new TournamentOperationsService(storage);
        operations.DrawGroups(tournament, 3, 1, false, 0);
        Check(tournament.Bracket.GroupStage.Groups.All(g => g.Count == 3));
        var originalMatches = tournament.Matches.Select(m => m.Id).ToList();
        tournament.Teams.Add(new Team { Name = "Новый участник" });
        storage.UpdateTournament(tournament);
        operations.AddUndrawnTeams(tournament);
        Check(tournament.Bracket.GroupStage.Groups.Select(g => g.Count).OrderBy(n => n).SequenceEqual(new[] { 3, 3, 4 }));
        Check(tournament.Matches.Count == 12 && originalMatches.All(id => tournament.Matches.Any(m => m.Id == id)));
        operations.RemoveTeam(tournament, tournament.Teams.Last().Id);
        Check(tournament.Matches.Count == 9 && originalMatches.All(id => tournament.Matches.Any(m => m.Id == id)));

        foreach (var match in tournament.Matches.ToList())
        {
            match.Status = "Сыгран";
            match.SetsScore = "3:0";
            operations.SaveStageMatch(tournament, match);
        }
        var semi = tournament.Matches.Single(m => m.Round < 0);
        semi.Status = "Сыгран";
        semi.SetsScore = "3:1";
        operations.SaveStageMatch(tournament, semi);
        var final = tournament.Matches.Single(m => m.Round == -2);
        Check(final.Team1Id != final.Team2Id && tournament.Matches.Count == 11);
        final.Status = "Сыгран";
        final.SetsScore = "1:3";
        operations.SaveStageMatch(tournament, final);
        Check(GroupPlayoffFormat.IsComplete(tournament) && GroupPlayoffFormat.Placements(tournament, tournament.Matches).Count() == 2);
    }

    private static void LoadSwiss()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(5); t.Type = "Швейцарка";
        store.CreateTournament(t);
        var service = new TournamentScheduleService(store, new MatchService()); var strategy = SwissStrategy();
        service.Prepare(t, strategy);
        Check(t.Matches.Count == 3);
        var ids = t.Matches.Select(m => m.Id).ToList(); long revision = t.Revision;
        var loaded = store.GetTournamentById(t.Id); service.Prepare(loaded, strategy);
        Check(loaded.Matches.Select(m => m.Id).OrderBy(x => x).SequenceEqual(ids.OrderBy(x => x)) && loaded.Revision == revision);
        Check(loaded.Matches.Single(m => m.Team2 == "BYE").IsBye);
    }
    private static void ReverseSchedule()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(2);
        var match = Played(t, 0, 1, "2", "1"); match.SetsBySet = "25:20;25:21"; t.Matches.Add(match);
        store.CreateTournament(t); t.Teams.Reverse();
        new TournamentScheduleService(store, new MatchService()).Prepare(t, new RoundRobinBergerScheduleStrategy());
        Check(t.Matches.Single().Id == match.Id && t.Matches[0].Team1Id == match.Team2Id);
        Check(t.Matches[0].Score.Left == 1 && t.Matches[0].Score.Right == 2 && t.Matches[0].SetsBySet == "20:25;21:25");
        long revision = t.Revision;
        new TournamentScheduleService(store, new MatchService()).Prepare(t, new RoundRobinBergerScheduleStrategy());
        Check(t.Revision == revision);
    }
    private static void RemoveTeam()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(4);
        var removedId = t.Teams[0].Id;
        var kept = Played(t, 1, 2, "3", "1", 5);
        kept.MatchNumber = 17; kept.MatchDate = new DateTime(2026, 10, 15); kept.Location = "Зал";
        var future = new Match { Team1Id = t.Teams[2].Id, Team2Id = t.Teams[3].Id,
            Team1 = t.Teams[2].Name, Team2 = t.Teams[3].Name, Round = 6, MatchNumber = 24 };
        t.Matches.AddRange(new[] { Played(t, 0, 1), kept, future,
            new Match { Team1 = t.Teams[0].Name, Team2 = t.Teams[3].Name } });
        store.CreateTournament(t);
        // Проверяем совместимость со старыми записями без ссылок по ID.
        t.Matches.Last().Team1Id = null; t.Matches.Last().Team2Id = null;
        new TournamentOperationsService(store).RemoveTeam(t, removedId);
        Check(t.Matches.Count == 2 && ReferenceEquals(t.Matches[0], kept) && t.Teams.Count == 3);
        t = store.GetTournamentById(t.Id);
        Check(t.PreserveSchedule && t.Matches.Count == 2 && t.Teams.All(x => x.Id != removedId));
        var before = Newtonsoft.Json.JsonConvert.SerializeObject(t.Matches);
        new TournamentScheduleService(store, new MatchService()).Prepare(t, new RoundRobinBergerScheduleStrategy());
        Check(before == Newtonsoft.Json.JsonConvert.SerializeObject(t.Matches));
        var saved = t.Matches.Single(m => m.Id == kept.Id);
        Check(saved.Round == 5 && saved.MatchNumber == 17 && saved.MatchDate == kept.MatchDate
            && saved.Team1QuickScore == "3" && saved.Team2QuickScore == "1" && saved.Location == "Зал");
        var rows = ((RoundRobinResultsData)new RoundRobinResultsProvider().ComputeResults(t, new ObservableCollection<Match>(t.Matches))).Rows;
        Check(rows.Count == 3 && rows.Sum(r => r.Wins) == 1 && rows.Sum(r => r.Losses) == 1);
        new TournamentOperationsService(store).RemoveTeam(t, t.Teams.Single(x => x.Id == kept.Team2Id).Id);
        t = store.GetTournamentById(t.Id);
        Check(t.Teams.Count == 2 && t.Matches.Count == 0);
        new TournamentScheduleService(store, new MatchService()).Prepare(t, new RoundRobinBergerScheduleStrategy());
        Check(t.Matches.Count == 0);
    }
    private static void RemoveTeamRollback()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament();
        t.Matches.Add(Played(t, 0, 1)); store.CreateTournament(t);
        var stale = store.GetTournamentById(t.Id); t.Name = "Новее"; store.UpdateTournament(t);
        var teams = stale.Teams; var matches = stale.Matches;
        Throws<StorageConflictException>(() => new TournamentOperationsService(store).RemoveTeam(stale, stale.Teams[0].Id));
        Check(ReferenceEquals(teams, stale.Teams) && ReferenceEquals(matches, stale.Matches) && !stale.PreserveSchedule);
        Check(store.GetTournamentById(t.Id).Teams.Count == 4);
    }
    private static void RemoveBracketTeam()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(); t.Type = "Олимпийский";
        var removed = new BracketMatch { Team1 = t.Teams[0], Team2 = t.Teams[1] };
        var kept = new BracketMatch { Team1 = t.Teams[2], Team2 = t.Teams[3], Score1 = "2", Score2 = "0" };
        var final = new BracketMatch { Team1 = t.Teams[0], Team2 = t.Teams[2] };
        removed.NextMatch = final; kept.NextMatch = final;
        t.Bracket = new TournamentBracket();
        t.Bracket.Rounds.Add(new BracketRound { Matches = new ObservableCollection<BracketMatch> { removed, kept } });
        t.Bracket.Rounds.Add(new BracketRound { Matches = new ObservableCollection<BracketMatch> { final } });
        store.CreateTournament(t);
        new TournamentOperationsService(store).RemoveTeam(t, t.Teams[0].Id);
        t = store.GetTournamentById(t.Id);
        Check(t.Bracket.PreserveStructure && t.Bracket.Rounds[1].Matches.Count == 0);
        var match = t.Bracket.Rounds[0].Matches.Single();
        Check(match.Id == kept.Id && match.Score1 == "2" && match.Score2 == "0" && match.MatchNumber == 2 && match.NextMatch == null);
    }
    private static void RoundRollback()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(); t.Type = "Швейцарка";
        store.CreateTournament(t); var stale = store.GetTournamentById(t.Id);
        t.Name = "Новее"; store.UpdateTournament(t);
        var previous = stale.Matches;
        Throws<StorageConflictException>(() => new TournamentScheduleService(store, new MatchService()).GenerateRound(stale, SwissStrategy(), 1));
        Check(ReferenceEquals(previous, stale.Matches) && stale.Matches.Count == 0);
    }
    private static void Concurrent(Func<Tournament> load, Action<Tournament> save)
    {
        var copies = new[] { load(), load() };
        using (var barrier = new System.Threading.Barrier(2))
        {
            var tasks = copies.Select((copy, index) => System.Threading.Tasks.Task.Run(() =>
            {
                copy.Name = "Параллельно " + index;
                barrier.SignalAndWait();
                try { save(copy); return true; }
                catch (StorageConflictException) { return false; }
            })).ToArray();
            System.Threading.Tasks.Task.WaitAll(tasks);
            Check(tasks.Count(task => task.Result) == 1);
        }
    }
    private static void ConcurrentSqlite()
    {
        var store = new SqliteStorageService(Database()); var t = Tournament(); store.CreateTournament(t);
        Concurrent(() => store.GetTournamentById(t.Id), item => store.UpdateTournament(item));
        Check(store.GetTournamentById(t.Id).Revision == 2);
    }
    private static void Composition()
    {
        var application = new SportHubBase.App();
        var configure = typeof(SportHubBase.App).GetMethod("ConfigureContainer", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        configure.Invoke(application, new object[] { Path.Combine(TestDirectory, "composition", "sporthub.db") });
        var storage = SportHubBase.App.Container.GetInstance<SportHubBase.Interfaces.IStorage>();
        var t = Tournament(); storage.CreateTournament(t);
        Check(storage.GetTournamentById(t.Id).Name == t.Name);
        application.InitializeComponent();
        application.ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;
        Run("Окно турнира: индикатор до обращения к хранилищу", TournamentLoading);
        Run("Расписание: счёт в карточке обновляется без повторного открытия", ScheduleCard);
        Run("Главная: ширина карточек и перенос команд", TeamCardLayout);
        Run("Настройки: выбор города и ручной ввод", TournamentCitySetting);
        SportHubBase.App.Container.Dispose();
    }

    private static void TournamentCitySetting()
    {
        var window = new SportHubBase.TournamentWindow(Guid.NewGuid());
        try
        {
            var tournament = Tournament();
            tournament.City = "Сочи";
            var field = (System.Windows.Controls.ComboBox)window.FindName("TournamentCity");
            field.DataContext = new { CurrentTournament = tournament, AvailableCities = new[] { "Сочи", "Казань" } };
            field.Measure(new System.Windows.Size(240, 40));
            field.Arrange(new System.Windows.Rect(0, 0, 240, 40));
            field.UpdateLayout();
            Check(field.Text == "Сочи");
            field.SelectedItem = "Казань";
            Check(tournament.City == "Казань");
            field.SetCurrentValue(System.Windows.Controls.ComboBox.TextProperty, "Адлер");
            Check(tournament.City == "Адлер");
        }
        finally { window.Close(); }
    }

    private static void TeamCardLayout()
    {
        var converter = new SportHubBase.Converters.TeamCardWidthConverter();
        double Cell(double width, int count) =>
            (double)converter.Convert(new object[] { width, count }, typeof(double), null, null);
        Check(Cell(792, 4) == 396);
        Check(Cell(1342, 4) == 335);
        Check(Cell(1342, 1) == 420);
        Check(Cell(792, 0) > 0);
    }

    private static void ScheduleCard()
    {
        var window = new SportHubBase.TournamentWindow(Guid.NewGuid());
        try
        {
            var match = new Match { MatchNumber = 1, Team1 = "Сокол", Team2 = "Волна" };
            var template = (System.Windows.DataTemplate)window.FindResource("ScheduleMatchCard");
            var card = new System.Windows.Controls.ContentPresenter { Content = match, ContentTemplate = template };
            card.Measure(new System.Windows.Size(740, double.PositiveInfinity));
            var score = (System.Windows.Controls.TextBlock)template.FindName("ScoreText", card);
            Check(score.Text == "—");
            match.Team1QuickScore = "0";
            match.Team2QuickScore = "0";
            Check(score.Text == "0:0");
            match.SetsScore = "3:1";
            Check(score.Text == "3:1");
            match.SetsScore = null;
            match.Team1QuickScore = null;
            Check(score.Text == "—");
        }
        finally { window.Close(); }
    }

    private static void TournamentLoading()
    {
        // Несуществующий ID: конструктор должен показать индикатор, не начинать синхронное чтение.
        var window = new SportHubBase.TournamentWindow(Guid.NewGuid());
        try
        {
            Check(window.DataContext == null);
            Check(((System.Windows.FrameworkElement)window.FindName("LoadingPanel")).Visibility == System.Windows.Visibility.Visible);
            Check(((System.Windows.FrameworkElement)window.FindName("TournamentContent")).Visibility == System.Windows.Visibility.Collapsed);
            Check(((System.Windows.Controls.ProgressBar)window.FindName("LoadingProgress")).IsIndeterminate);
        }
        finally { window.Close(); }
    }
    private static string ReleaseJson(string tag, string name = null, string url = null)
    {
        return new Newtonsoft.Json.Linq.JObject {
            ["tag_name"] = tag, ["body"] = "Изменения версии", ["draft"] = false, ["prerelease"] = false,
            ["assets"] = new Newtonsoft.Json.Linq.JArray(new Newtonsoft.Json.Linq.JObject {
                ["name"] = name ?? "SportHubBase-" + tag.TrimStart('v', 'V') + ".zip",
                ["state"] = "uploaded", ["browser_download_url"] = url ?? "https://github.com/SniperTormenta/SportHub/releases/download/" + tag + "/SportHubBase-" + tag.TrimStart('v', 'V') + ".zip"
            })
        }.ToString();
    }
    private static void UpdateVersions()
    {
        var release = UpdateRelease.FromGitHubJson(ReleaseJson("v1.2.3"), "SniperTormenta/SportHub");
        Check(release.IsNewerThan(new Version(1, 2, 2, 0)));
        Check(!release.IsNewerThan(new Version(1, 2, 3, 0)) && !release.IsNewerThan(new Version(2, 0)));
        Check(release.DownloadUrl.AbsoluteUri.EndsWith("/SportHubBase-1.2.3.zip"));
        Check(!UpdateRelease.FromGitHubJson(ReleaseJson("V1.0"), "SniperTormenta/SportHub").IsNewerThan(new Version(1, 0, 0, 0)));
        Throws<InvalidOperationException>(() => UpdateRelease.FromGitHubJson(ReleaseJson("latest"), "SniperTormenta/SportHub"));
    }
    private static void UpdateLinks()
    {
        foreach (var url in new[] { "https://example.org/archive.zip", "file:///C:/update.exe", "https://github.com/Other/Repo/releases/download/v2/test.zip" })
        {
            var release = UpdateRelease.FromGitHubJson(ReleaseJson("v2.0", null, url), "SniperTormenta/SportHub");
            Check(release.DownloadUrl.AbsoluteUri == "https://github.com/SniperTormenta/SportHub/releases/tag/v2.0");
        }
        var missing = UpdateRelease.FromGitHubJson(ReleaseJson("v2.0", "update.xml"), "SniperTormenta/SportHub");
        Check(missing.DownloadUrl.AbsolutePath.EndsWith("/releases/tag/v2.0"));
    }
    private static void UpdateUnpublished()
    {
        var json = Newtonsoft.Json.Linq.JObject.Parse(ReleaseJson("v2.0"));
        json["draft"] = true;
        Check(UpdateRelease.FromGitHubJson(json.ToString(), "SniperTormenta/SportHub") == null);
        json["draft"] = false; json["prerelease"] = true;
        Check(UpdateRelease.FromGitHubJson(json.ToString(), "SniperTormenta/SportHub") == null);
        Check(!UpdateRelease.IsValidRepository("../invalid?repo") && UpdateRelease.IsValidRepository("SniperTormenta/SportHub"));
    }
}
