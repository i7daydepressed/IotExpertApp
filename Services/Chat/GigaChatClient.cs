using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;

namespace IotExpertApp.Services.Chat;

public sealed record GigaChatMessage(string Role, string Content);

public sealed class GigaChatException : Exception {
    public GigaChatException(string message) : base(message) { }
}

public sealed class GigaChatClient {
    private const string KeyVariable = "GIGACHAT_AUTH_KEY";
    private const string OAuthUrl = "https://ngw.devices.sberbank.ru:9443/api/v2/oauth";
    private const string ChatUrl = "https://api.giga.chat/v1/chat/completions";
    private const string ChatModel = "GigaChat-3-Ultra";
    private static readonly Lazy<string?> ConfiguredKey = new Lazy<string?>(() => {
        string settings = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return ReadConfiguredKey(Path.Combine(Environment.CurrentDirectory, ".env"),
            string.IsNullOrEmpty(settings) ? null : Path.Combine(settings, "IotExpertApp", ".env"),
            Environment.GetEnvironmentVariable(KeyVariable));
    });
    private static readonly Lazy<X509Certificate2?> GigaChatRoot = new Lazy<X509Certificate2?>(LoadRootCertificate);
    private static readonly HttpClient SharedHttp = new HttpClient(new HttpClientHandler {
        AllowAutoRedirect = false,
        ServerCertificateCustomValidationCallback = ValidateServerCertificate
    }) {
        Timeout = TimeSpan.FromSeconds(45)
    };

    private readonly HttpClient http;
    private readonly Func<string?> readAuthorizationKey;
    private readonly SemaphoreSlim tokenGate = new SemaphoreSlim(1, 1);
    private AccessToken? cachedToken;

    public GigaChatClient() : this(SharedHttp, () => ConfiguredKey.Value) { }

    public GigaChatClient(HttpClient http, Func<string?> readAuthorizationKey) {
        this.http = http;
        this.readAuthorizationKey = readAuthorizationKey;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(readAuthorizationKey());

    // При запуске из Finder рабочая папка может отличаться от каталога проекта.
    // Явно созданный пустой .env отключает подстановку пользовательского ключа.
    internal static string? ReadConfiguredKey(string projectFile, string? userFile, string? processKey) {
        string path = File.Exists(projectFile) || userFile is null ? projectFile : userFile;
        return ReadAuthorizationKey(path, processKey);
    }

    internal static string? ReadAuthorizationKey(string dotenvPath, string? processKey) {
        if (!string.IsNullOrWhiteSpace(processKey)) return processKey.Trim();

        try {
            foreach (string line in File.ReadLines(dotenvPath)) {
                int separator = line.IndexOf('=');
                if (separator < 0 || !line.AsSpan(0, separator).Trim().SequenceEqual(KeyVariable)) continue;

                string value = line[(separator + 1)..].Trim();
                if (value.Length >= 2 && (value[0] is '\'' or '"') && value[0] == value[^1])
                    value = value[1..^1];
                return string.IsNullOrWhiteSpace(value) ? null : value;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) {
            // Вкладка показывает отсутствие ключа, а диагностика стенда работает дальше.
        }
        return null;
    }

    private static X509Certificate2? LoadRootCertificate() {
        using Stream? resource = typeof(GigaChatClient).Assembly.GetManifestResourceStream("IotExpertApp.GigaChat.RussianTrustedRootCA");
        if (resource is null) return null;
        using MemoryStream certificate = new MemoryStream();
        resource.CopyTo(certificate);
        return X509CertificateLoader.LoadCertificate(certificate.ToArray());
    }

    private static bool ValidateServerCertificate(HttpRequestMessage request, X509Certificate2? certificate,
        X509Chain? platformChain, SslPolicyErrors errors) {
        if (errors == SslPolicyErrors.None) return true;
        const X509ChainStatusFlags trustErrors = X509ChainStatusFlags.UntrustedRoot | X509ChainStatusFlags.PartialChain;
        if (errors != SslPolicyErrors.RemoteCertificateChainErrors || certificate is null || platformChain is null
            || request.RequestUri?.Host is not ("ngw.devices.sberbank.ru" or "api.giga.chat")
            || platformChain.ChainStatus.Any(status => (status.Status & ~trustErrors) != X509ChainStatusFlags.NoError)
            || GigaChatRoot.Value is not X509Certificate2 root) {
            return false;
        }

        // Перепроверяем только цепочку GigaChat. Имя узла уже проверено платформой.
        using X509Chain chain = new X509Chain();
        chain.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        chain.ChainPolicy.CustomTrustStore.Add(root);
        chain.ChainPolicy.ApplicationPolicy.Add(new Oid("1.3.6.1.5.5.7.3.1")); // TLS-сервер
        chain.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck; // как у стандартного HttpClientHandler
        chain.ChainPolicy.DisableCertificateDownloads = true;
        for (int index = 1; index < platformChain.ChainElements.Count; index++) {
            chain.ChainPolicy.ExtraStore.Add(platformChain.ChainElements[index].Certificate);
        }
        return chain.Build(certificate);
    }

    public async Task<string> CompleteAsync(string systemPrompt, IReadOnlyList<GigaChatMessage> messages,
        CancellationToken cancellationToken = default) {
        cancellationToken.ThrowIfCancellationRequested();
        string? key = readAuthorizationKey()?.Trim();
        if (string.IsNullOrEmpty(key)) {
            throw new GigaChatException("Для подключения GigaChat задайте " + KeyVariable + " в .env или в окружении.");
        }
        if (key.Any(char.IsWhiteSpace)) {
            throw new GigaChatException("Проверьте " + KeyVariable + " в настройках. Нужен ключ авторизации без пробелов.");
        }

        GigaChatMessage[] history = new[] { new GigaChatMessage("system", systemPrompt) }.Concat(messages).ToArray();
        try {
            AccessToken token = await GetTokenAsync(key, null, cancellationToken).ConfigureAwait(false);
            using HttpResponseMessage response = await SendChatAsync(token, history, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.Unauthorized) {
                return await ReadAnswerAsync(response, cancellationToken).ConfigureAwait(false);
            }

            // Если сервер досрочно отклонил токен, обновляем его и повторяем запрос один раз.
            token = await GetTokenAsync(key, token, cancellationToken).ConfigureAwait(false);
            using HttpResponseMessage retry = await SendChatAsync(token, history, cancellationToken).ConfigureAwait(false);
            return await ReadAnswerAsync(retry, cancellationToken).ConfigureAwait(false);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.SecureConnectionError) {
            throw new GigaChatException("Не удалось установить защищённое соединение с GigaChat. Проверьте доверие к сертификатам сервиса.");
        }
        catch (HttpRequestException) {
            throw new GigaChatException("Не удалось связаться с GigaChat. Проверьте подключение к Интернету.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            throw new GigaChatException("GigaChat не ответил вовремя. Повторите запрос.");
        }
        catch (JsonException) {
            throw new GigaChatException("GigaChat вернул ответ в неожиданном формате.");
        }
    }

    private async Task<AccessToken> GetTokenAsync(string key, AccessToken? rejectedToken, CancellationToken cancellationToken) {
        await tokenGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try {
            if (cachedToken is not null && cachedToken.Key == key && !ReferenceEquals(cachedToken, rejectedToken)
                && cachedToken.ExpiresAt > DateTimeOffset.UtcNow.AddSeconds(30)) {
                return cachedToken;
            }

            using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, OAuthUrl);
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", key);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.Add("RqUID", Guid.NewGuid().ToString());
            request.Content = new FormUrlEncodedContent(new[] {
                new KeyValuePair<string, string>("scope", "GIGACHAT_API_PERS")
            });
            using HttpResponseMessage response = await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) {
                throw HttpError(response.StatusCode, authorizing: true);
            }

            OAuthResponse? result = await response.Content.ReadFromJsonAsync<OAuthResponse>(cancellationToken).ConfigureAwait(false);
            if (result?.Token is not string value || value.Length == 0 || value.Any(char.IsWhiteSpace)
                || result.ExpiresAt <= 0 || result.ExpiresAt > 253_402_300_799_999) {
                throw new GigaChatException("GigaChat вернул неполные данные для авторизации.");
            }

            // В ответах API встречается Unix-время в секундах и миллисекундах.
            DateTimeOffset expiresAt = result.ExpiresAt >= 10_000_000_000
                ? DateTimeOffset.FromUnixTimeMilliseconds(result.ExpiresAt)
                : DateTimeOffset.FromUnixTimeSeconds(result.ExpiresAt);
            if (expiresAt <= DateTimeOffset.UtcNow) {
                throw new GigaChatException("GigaChat выдал токен с истекшим сроком действия. Проверьте системное время.");
            }
            cachedToken = new AccessToken(key, value, expiresAt);
            return cachedToken;
        }
        finally {
            tokenGate.Release();
        }
    }

    private async Task<HttpResponseMessage> SendChatAsync(AccessToken token, GigaChatMessage[] history, CancellationToken cancellationToken) {
        using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, ChatUrl);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
        request.Headers.Accept.ParseAdd("application/json");
        request.Content = JsonContent.Create(new { model = ChatModel, messages = history, stream = false });
        return await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<string> ReadAnswerAsync(HttpResponseMessage response, CancellationToken cancellationToken) {
        if (!response.IsSuccessStatusCode) {
            throw HttpError(response.StatusCode, authorizing: false);
        }
        ChatResponse? result = await response.Content.ReadFromJsonAsync<ChatResponse>(cancellationToken).ConfigureAwait(false);
        string? answer = result?.Choices?.FirstOrDefault()?.Message?.Content?.Trim();
        return string.IsNullOrEmpty(answer) ? throw new GigaChatException("GigaChat не вернул текст ответа.") : answer;
    }

    private static GigaChatException HttpError(HttpStatusCode status, bool authorizing) => new GigaChatException(status switch {
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => authorizing
            ? "GigaChat отклонил авторизацию. Проверьте ключ для личного доступа " + KeyVariable + "."
            : "GigaChat отклонил доступ к модели. Проверьте настройки проекта GigaChat API.",
        HttpStatusCode.TooManyRequests => "Достигнут лимит запросов GigaChat. Повторите запрос позже.",
        HttpStatusCode.UnprocessableEntity => "GigaChat отклонил содержимое запроса. Попробуйте начать новый чат.",
        >= HttpStatusCode.InternalServerError => "Сервис GigaChat временно недоступен. Повторите запрос позже.",
        _ => "GigaChat отклонил " + (authorizing ? "запрос авторизации" : "запрос к модели") + " (HTTP " + (int)status + ")."
    });

    private sealed class AccessToken(string key, string value, DateTimeOffset expiresAt) {
        public string Key { get; } = key;
        public string Value { get; } = value;
        public DateTimeOffset ExpiresAt { get; } = expiresAt;
    }

    private sealed record OAuthResponse([property: JsonPropertyName("access_token")] string? Token,
        [property: JsonPropertyName("expires_at")] long ExpiresAt);
    private sealed record ChatResponse(Choice[]? Choices);
    private sealed record Choice(GigaChatMessage? Message);
}
