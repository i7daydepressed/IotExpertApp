using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IotExpertApp.Services.Chat;
using IotExpertApp.Services.Knowledge;

namespace IotExpertApp.ViewModels;

public sealed record DiagnosticChatEntry(string Author, string Text, bool IsOperator);

public partial class DiagnosticChatViewModel : ViewModelBase {
    private const string NoKey = "Добавьте GIGACHAT_AUTH_KEY в файл .env рядом с IotExpertApp.csproj и перезапустите приложение.";
    private const string Ready = "В GigaChat передаются сообщения и сводка стенда.";
    private readonly GigaChatClient client;
    private readonly Func<StandChatSnapshot>? readStand;
    private DiagnosticChatSession? session;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    private string draft = "";

    [ObservableProperty]
    private string statusMessage;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SendCommand))]
    [NotifyCanExecuteChangedFor(nameof(RestartCommand))]
    private bool isBusy;

    public ObservableCollection<DiagnosticChatEntry> Messages { get; } = new ObservableCollection<DiagnosticChatEntry>();
    public bool IsConfigured => client.IsConfigured;

    public DiagnosticChatViewModel(GigaChatClient client, Func<StandChatSnapshot>? readStand = null) {
        this.client = client;
        this.readStand = readStand;
        statusMessage = IsConfigured ? Ready : NoKey;
        AddGreeting();
    }

    private void AddGreeting() => Messages.Add(new DiagnosticChatEntry("Помощник",
        "Спросите «Каково состояние стенда?» или начните ручную консультацию.", false));

    private bool CanSend() => IsConfigured && !IsBusy && !string.IsNullOrWhiteSpace(Draft);
    private bool CanRestart() => !IsBusy;

    [RelayCommand(CanExecute = nameof(CanRestart))]
    private void Restart() {
        session = null;
        Messages.Clear();
        Draft = "";
        StatusMessage = IsConfigured ? Ready : NoKey;
        AddGreeting();
    }

    [RelayCommand(CanExecute = nameof(CanSend))]
    private async Task SendAsync(CancellationToken cancellationToken) {
        string input = Draft.Trim();
        if (input.Length > 2000) {
            StatusMessage = "Сократите сообщение до 2000 символов.";
            return;
        }

        IsBusy = true;
        try {
            session ??= new DiagnosticChatSession(new KnowledgeBaseService().Load(
                Path.Combine(AppContext.BaseDirectory, "Knowledge", "lr1-strategies.json")));
            StandChatSnapshot? snapshot = readStand?.Invoke();
            string? reply = session.TryReplyLocally(input);
            if (reply is null) {
                StatusMessage = "Ждём ответ GigaChat…";
                // До успешного ответа черновик остаётся доступным для повторной отправки.
                List<GigaChatMessage> history = Messages.Skip(1).TakeLast(12)
                    .Select(message => new GigaChatMessage(message.IsOperator ? "user" : "assistant", message.Text)).ToList();
                history.Add(new GigaChatMessage("user", session.MessageForModel(input, snapshot)));
                string modelReply = await client.CompleteAsync(session.BuildPrompt(), history, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (session.IsManualActive) {
                    DiagnosticChatSession.ModelReply turn = session.KeepDialogueContext(
                        DiagnosticChatSession.ParseReply(modelReply), snapshot, input);
                    if (session.NeedsStandText(turn, snapshot)) {
                        try {
                            string text = await client.CompleteAsync(
                                DiagnosticChatSession.BuildStandTextPrompt(turn.Action!), history, cancellationToken);
                            turn = turn with { Text = text.Trim() };
                        }
                        catch (GigaChatException) {
                            // При сбое второй попытки остаётся локальный ответ по тому же снимку.
                        }
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    reply = session.Reply(turn, snapshot, input);
                } else {
                    reply = session.ReplyInConversation(modelReply, snapshot);
                }
            }
            Messages.Add(new DiagnosticChatEntry("Вы", input, true));
            Messages.Add(new DiagnosticChatEntry("Помощник", reply, false));
            if (Draft.Trim().Equals(input, StringComparison.Ordinal)) Draft = "";
            StatusMessage = Ready;
        }
        catch (GigaChatException exception) {
            StatusMessage = exception.Message;
        }
        catch (OperationCanceledException) {
            StatusMessage = "Запрос отменён или GigaChat не ответил вовремя.";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) {
            StatusMessage = "Не удалось загрузить базу знаний консультации.";
        }
        finally {
            IsBusy = false;
        }
    }
}
