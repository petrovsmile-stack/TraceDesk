using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using TraceDesk.Core;
using static TraceDesk.Avalonia.ToolEditorUi;

namespace TraceDesk.Avalonia;

public sealed partial class MainWindow
{
    private bool tourOpen;
    private static readonly (string Title, string Text)[] Guide =
    [
        ("Начните захват", "Нажмите «Начать захват». Задайте адрес прокси в тестовом клиенте или воспользуйтесь кнопкой системного подключения."),
        ("Найдите запрос", "Введите часть URL или выберите хост слева. Для нескольких условий откройте «Фильтры» и сохраните набор."),
        ("Откройте детали", "Выберите строку в журнале. В инспекторе доступны заголовки, тело, дерево JSON и Raw. Ctrl+F или ⌘F ищет по текущему тексту."),
        ("Сравните или повторите", "Выделите две записи и нажмите D для сравнения. Клавиша R открывает редактор выбранного запроса."),
        ("Проверьте правила", "Брейкпоинты, локальные подмены и скрипты находятся в меню «Инструменты». Начните с локального тестового обмена.")
    ];

    private async void ShowFullHelp(object? sender, RoutedEventArgs e)
    {
        var sections = new StackPanel { Width = 480, Spacing = 8 };
        foreach (var (title, text) in Guide)
        {
            sections.Children.Add(Label(title));
            sections.Children.Add(Note(text));
        }
        sections.Children.Add(Note("Для HTTPS настройте сертификат TraceDesk и добавьте нужный хост в список просмотра HTTPS. Клавиши меняются в настройках."));
        await Dialog("Справка TraceDesk", sections);
    }

    private async void OpenTour(object? sender, RoutedEventArgs e)
    {
        if (tourOpen) return;
        tourOpen = true;
        try
        {
            int step = 0;
            var title = Label("");
            title.FontSize = 17;
            var text = Note();
            var position = Note();
            var previous = Button("Назад", () => { });
            Window? tour = null;
            var next = Button("Далее", () => { }, primary: true);
            var skip = Button("Закрыть", () => tour?.Close());
            var check = Button("Проверить захват", async () =>
            {
                try
                {
                    if (!session.Running) session.Start(settings.Port);
                    UpdateCaptureStatus();
                    ShowSentExchange(await session.SendAsync(new Packet { Url = TraceSession.SampleUrl }));
                    tour?.Close();
                }
                catch (Exception ex) { Message(position, ex.Message, "Error"); }
            });
            var pane = new StackPanel { Width = 495, Margin = new Thickness(14), Spacing = 11, Children =
                { position, title, text, Row(previous, next, check, skip) } };
            tour = new Window
            {
                Title = "Знакомство с TraceDesk", CanResize = false, Content = pane,
                SizeToContent = SizeToContent.WidthAndHeight, WindowStartupLocation = WindowStartupLocation.CenterOwner
            };
            previous.Click += (_, _) => { step--; Refresh(); };
            next.Click += (_, _) =>
            {
                if (step == Guide.Length - 1) tour.Close();
                else { step++; Refresh(); }
            };
            Refresh();
            await tour.ShowDialog(this);
            journalConfig = journalConfig with { TourSeen = true };
            SaveJournalConfiguration();

            void Refresh()
            {
                title.Text = Guide[step].Title;
                text.Text = Guide[step].Text;
                position.Text = $"{step + 1} из {Guide.Length}";
                previous.IsEnabled = step > 0;
                next.Content = step == Guide.Length - 1 ? "Готово" : "Далее";
                check.IsVisible = step == Guide.Length - 1;
            }
        }
        finally { tourOpen = false; }
    }
}
