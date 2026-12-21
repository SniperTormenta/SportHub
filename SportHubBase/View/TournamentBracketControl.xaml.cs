using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using SportHubBase.Services.Results.Data;

namespace SportHubBase.View
{
    public partial class TournamentBracketControl : UserControl
    {
        private const int WidthCard = 268, Step = 318, Pitch = 132;
        private static readonly Brush Ink = Palette("#111418");
        private static readonly Brush Muted = Palette("#617589");
        private static readonly Brush Accent = Palette("#137FEC");
        private static readonly Brush Highlight = Palette("#E0F2FE");
        private static readonly Brush Divider = Palette("#E2E8F0");

        private static Brush Palette(string hex)
        {
            var brush = (SolidColorBrush)new BrushConverter().ConvertFromString(hex);
            brush.Freeze();
            return brush;
        }

        public TournamentBracketControl()
        {
            InitializeComponent();
            DataContextChanged += (s, e) => Draw(e.NewValue);
        }

        private void Draw(object source)
        {
            Board.Children.Clear();
            Board.Width = Board.Height = 0;
            var cards = source as IEnumerable<PlayoffCard>;
            if (source is OlympicBracketResultsData results && results.Bracket != null)
            {
                var olympic = new List<PlayoffCard>();
                void AddMatch(Models.BracketMatch m, string title, int column)
                {
                    olympic.Add(new PlayoffCard
                    {
                        Column = column, Index = m.MatchIndex, Title = title, Bronze = m.IsBronzeMatch,
                        Home = m.Team1?.Name, Away = m.Team2?.Name, Number = m.MatchNumber,
                        Left = m.Score1, Right = m.Score2,
                        Winner = m.Winner == null ? 0 : m.Winner == m.Team1 ? 1 : 2
                    });
                }
                var rounds = results.Bracket.Rounds;
                for (int i = 0; i < rounds.Count; i++)
                    foreach (var match in rounds[i].Matches)
                        AddMatch(match, rounds[i].Name, i);
                if (results.Bracket.BronzeMatch != null && !olympic.Any(c => c.Bronze))
                    AddMatch(results.Bracket.BronzeMatch, "За 3-е место", Math.Max(0, rounds.Count - 1));
                cards = olympic;
            }
            foreach (var cup in (cards ?? Enumerable.Empty<PlayoffCard>()).GroupBy(c => c.Cup))
            {
                if (cup.Key > 0)
                {
                    var title = Label(cup.Key == 1 ? "Основная сетка" : $"За {cup.Key}-е место", Ink);
                    title.FontSize = 17;
                    Put(title, 0, Board.Height);
                }
                DrawCup(cup.ToList(), Board.Height);
            }
            if (Board.Children.Count == 0)
                Put(Label("Сетка появится после жеребьёвки", Ink), 12, 16);
        }

        private void DrawCup(List<PlayoffCard> cards, double top)
        {
            var main = cards.Where(c => !c.Bronze).ToDictionary(c => (c.Column, c.Index));
            double Center(PlayoffCard c) => top + 26 + Pitch * (c.Index + .5) * Math.Pow(2, c.Column);
            double bottom = main.Values.Select(Center).DefaultIfEmpty(top).Max() + 66;
            foreach (var c in cards)
            {
                double x = Step * c.Column;
                double y = c.Bronze ? bottom + 66 : Center(c);
                if (!c.Bronze && main.TryGetValue((c.Column + 1, c.Index / 2), out var target))
                {
                    double mid = x + WidthCard + 25;
                    Put(new Polyline
                    {
                        Stroke = Divider, StrokeThickness = 2,
                        Points = new PointCollection { new Point(x + WidthCard, y), new Point(mid, y),
                            new Point(mid, Center(target)), new Point(x + Step, Center(target)) }
                    }, 0, 0);
                }
                var panel = new StackPanel();
                var header = new DockPanel { Height = 28, Margin = new Thickness(12, 0, 12, 0) };
                var number = Label(c.Number.HasValue ? "№ " + c.Number : "", Muted);
                DockPanel.SetDock(number, Dock.Right);
                header.Children.Add(number);
                header.Children.Add(Label(c.Title, Accent));
                panel.Children.Add(header);
                panel.Children.Add(TeamRow(c.Home, c.Left, c.Winner == 1));
                panel.Children.Add(TeamRow(c.Away, c.Right, c.Winner == 2));
                Put(new Border { Width = WidthCard, Background = Brushes.White, CornerRadius = new CornerRadius(10),
                    BorderBrush = Divider, BorderThickness = new Thickness(1),
                    Padding = new Thickness(0, 0, 0, 5), Child = panel }, x, y - 51);
                Board.Width = Math.Max(Board.Width, x + WidthCard);
                Board.Height = Math.Max(Board.Height, y + 66);
            }
        }

        private static FrameworkElement TeamRow(string team, string score, bool won)
        {
            var row = new DockPanel { Height = 34, Background = won ? Highlight : Brushes.White };
            var points = Label(string.IsNullOrEmpty(score) ? "–" : score, won ? Accent : Ink);
            points.Width = 40;
            points.TextAlignment = TextAlignment.Center;
            DockPanel.SetDock(points, Dock.Right);
            row.Children.Add(points);
            var name = Label(team ?? "Участник не определён", team == null ? Muted : Ink);
            name.Margin = new Thickness(12, 0, 0, 0);
            name.FontSize = 14;
            name.FontWeight = won ? FontWeights.Bold : FontWeights.Normal;
            row.Children.Add(name);
            return row;
        }

        private static TextBlock Label(string text, Brush color) => new TextBlock
        {
            Text = text, ToolTip = text, Foreground = color, FontWeight = FontWeights.SemiBold,
            TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
        };

        private void Put(UIElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            Board.Children.Add(element);
        }
    }
}
