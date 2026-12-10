using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Security.Cryptography;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SportHubBase.Models;
using SportHubBase.Services.Export;
using SportHubBase.Services.Results;
using SportHubBase.Services.Results.Data;
using SportHubBase.Services.Scheduling.Swiss;
using SportHubBase.Services.Statistics;

namespace SportHubBase.Services
{
    /// <summary>Доступ к PostgreSQL через HTTPS API. Реквизиты БД клиенту не передаются.</summary>
    public sealed class HttpTournamentStorageService
    {
        private readonly ConcurrentDictionary<string, string> _tokens = new ConcurrentDictionary<string, string>();
        private readonly ConcurrentDictionary<string, byte> _checkedSessions = new ConcurrentDictionary<string, byte>();
        private static readonly HttpClient Client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 20 * 1024 * 1024 };

        public static bool IsHttp(string address) => address != null &&
            (address.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || address.StartsWith("http://", StringComparison.OrdinalIgnoreCase));

        public static string NormalizeAddress(string address)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme != "https" ||
                !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new InvalidOperationException("Укажите HTTPS-адрес SportHub без паролей, параметров и фрагментов.");
            return uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        }

        private static string Key(string address, Guid id) => NormalizeAddress(address) + "/" + id;
        private static string TokenPath(string key)
        {
            using (var sha = SHA256.Create())
            {
                var filename = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-", "") + ".dat";
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SportHub", "Sessions", filename);
            }
        }

        private static void Forget(string key)
        {
            var path = TokenPath(key);
            if (File.Exists(path)) File.Delete(path);
        }

        private static void Remember(string key, string token)
        {
            var path = TokenPath(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser);
            File.WriteAllBytes(path, bytes);
        }

        public bool IsUnlocked(Tournament tournament)
        {
            var key = Key(tournament.ServerAddress, tournament.Id);
            if (_tokens.ContainsKey(key)) return true;
            if (!_checkedSessions.TryAdd(key, 0)) return false;
            try
            {
                var path = TokenPath(key);
                if (!File.Exists(path)) return false;
                var token = Encoding.UTF8.GetString(ProtectedData.Unprotect(File.ReadAllBytes(path), Encoding.UTF8.GetBytes(key), DataProtectionScope.CurrentUser));
                _tokens[key] = token;
                // Проверяем серверную сессию при восстановлении, а не доверяем файлу.
                Send(tournament.ServerAddress, "/tournaments/" + tournament.Id + "/session", HttpMethod.Get, id: tournament.Id);
                return true;
            }
            catch (Exception ex)
            {
                _tokens.TryRemove(key, out _);
                // При сетевом сбое сохраняем файл для следующей попытки.
                _checkedSessions.TryRemove(key, out _);
                ErrorLog.Write("Восстановление сессии организатора", ex);
                return false;
            }
        }

        private JToken Send(string address, string path, HttpMethod method, object body = null, Guid? id = null)
        {
            var root = NormalizeAddress(address);
            using (var request = new HttpRequestMessage(method, root + path))
            {
                if (id.HasValue && _tokens.TryGetValue(Key(address, id.Value), out var token))
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                if (body != null) request.Content = new StringContent(JsonConvert.SerializeObject(body,
                    new JsonSerializerSettings { ReferenceLoopHandling = ReferenceLoopHandling.Ignore }), Encoding.UTF8, "application/json");
                using (var response = Client.SendAsync(request).GetAwaiter().GetResult())
                {
                    if (response.StatusCode == HttpStatusCode.Conflict) throw new StorageConflictException();
                    if (response.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        if (id.HasValue)
                        {
                            var key = Key(address, id.Value);
                            _tokens.TryRemove(key, out _);
                            Forget(key);
                        }
                        throw new InvalidOperationException("Войдите как организатор: неверные реквизиты или срок сессии истёк.");
                    }
                    if (response.StatusCode == HttpStatusCode.Forbidden) throw new InvalidOperationException("У этой учётной записи нет прав на действие.");
                    if ((int)response.StatusCode == 429) throw new InvalidOperationException("Слишком много попыток входа. Повторите через 10 минут.");
                    if (!response.IsSuccessStatusCode) throw new InvalidOperationException("Сервер SportHub не выполнил запрос (HTTP " + (int)response.StatusCode + "). Обновите турнир и проверьте подключение.");
                    return JToken.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
                }
            }
        }

        public List<Tournament> GetRemoteTournamentsList(string address) =>
            Send(address, "/tournaments", HttpMethod.Get).ToObject<List<Tournament>>();

        public Tournament GetTournamentById(Guid id, string address) =>
            Send(address, "/tournaments/" + id, HttpMethod.Get, id: id).ToObject<Tournament>();

        public void Unlock(Tournament tournament, string login, string password, bool remember = false)
        {
            var reply = Send(tournament.ServerAddress, "/tournaments/" + tournament.Id + "/session", HttpMethod.Post,
                new { login, password, remember });
            var key = Key(tournament.ServerAddress, tournament.Id);
            var token = (string)reply["token"];
            if (remember)
            {
                try { Remember(key, token); }
                catch (Exception ex)
                {
                    _tokens[key] = token;
                    try { Send(tournament.ServerAddress, "/tournaments/" + tournament.Id + "/session", HttpMethod.Delete, id: tournament.Id); }
                    finally { _tokens.TryRemove(key, out _); }
                    throw new InvalidOperationException("Не удалось безопасно сохранить вход Windows. Проверьте доступ к профилю пользователя.", ex);
                }
            }
            else Forget(key);
            _tokens[key] = token;
            _checkedSessions.TryAdd(key, 0);
        }

        public void Lock(Tournament tournament)
        {
            try { Send(tournament.ServerAddress, "/tournaments/" + tournament.Id + "/session", HttpMethod.Delete, id: tournament.Id); }
            finally
            {
                var key = Key(tournament.ServerAddress, tournament.Id);
                _tokens.TryRemove(key, out _);
                _checkedSessions.TryRemove(key, out _);
                Forget(key);
            }
        }

        public void UpdateTournament(Tournament tournament)
        {
            var reply = Send(tournament.ServerAddress, "/tournaments/" + tournament.Id, HttpMethod.Put,
                BuildPayload(tournament), tournament.Id);
            tournament.Revision = (long)reply["revision"];
        }

        public void CreateTournament(Tournament tournament, string login, string password)
        {
            var reply = Send(tournament.ServerAddress, "/session", HttpMethod.Post, new { login, password, remember = true });
            var key = Key(tournament.ServerAddress, tournament.Id);
            _tokens[key] = (string)reply["token"];
            try
            {
                // Проверяем защищённое хранение до создания, чтобы ошибка профиля не оставила неожиданный турнир.
                Remember(key, _tokens[key]);
                var created = Send(tournament.ServerAddress, "/tournaments", HttpMethod.Post, BuildPayload(tournament), tournament.Id);
                tournament.Revision = (long)created["revision"];
                _checkedSessions.TryAdd(key, 0);
                tournament.OrganizerPasswordHash = null;
                tournament.OrganizerLogin = null;
            }
            catch
            {
                try { Lock(tournament); } catch (Exception ex) { ErrorLog.Write("Отзыв сессии создания", ex); }
                throw;
            }
        }

        private static object BuildPayload(Tournament tournament)
        {
            var statisticsFactory = new StatisticsCalculatorFactory();
            var resultsFactory = new ResultsProviderFactory(new TiebreakerCalculator(statisticsFactory), new PlayedMatchesService());
            var matches = new ObservableCollection<Match>(tournament.Matches);
            var results = resultsFactory.GetProvider(tournament).ComputeResults(tournament, matches);
            var rows = (results as RoundRobinResultsData)?.Rows ?? Enumerable.Empty<ResultRow>();
            var statistics = statisticsFactory.GetCalculator(tournament.SportType).Calculate(tournament, matches, rows);
            var export = new TournamentJsonExportService().BuildExportModel(tournament, results, statistics);
            return new { document = tournament, export };
        }

        public void DeleteTournament(Tournament tournament) => Send(tournament.ServerAddress,
            "/tournaments/" + tournament.Id, HttpMethod.Delete, new { revision = tournament.Revision }, tournament.Id);
    }
}
