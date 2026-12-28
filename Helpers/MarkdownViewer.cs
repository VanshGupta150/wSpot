using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace wSpot.Helpers
{
    public static class MarkdownViewer
    {
        public static readonly DependencyProperty MarkdownProperty =
            DependencyProperty.RegisterAttached(
                "Markdown", typeof(string), typeof(MarkdownViewer),
                new PropertyMetadata(string.Empty, OnMarkdownChanged));

        public static string GetMarkdown(DependencyObject element) => (string)element.GetValue(MarkdownProperty);
        public static void SetMarkdown(DependencyObject element, string value) => element.SetValue(MarkdownProperty, value);

        private static Brush Res(string key, Brush fallback) =>
            Application.Current?.TryFindResource(key) as Brush ?? fallback;

        private static Brush NormalBrush => Res("TextPrimaryBrush", FallbackNormalBrush);
        private static Brush BoldBrush => Res("TextPrimaryBrush", FallbackBoldBrush);
        private static Brush ItalicBrush => Res("TextSecondaryBrush", FallbackItalicBrush);
        private static Brush HeadingCyanBrush => Res("AccentCyanBrush", FallbackHeadingCyanBrush);
        private static Brush AccentBlueBrush => Res("AccentBlueBrush", FallbackAccentBlueBrush);
        private static Brush InlineCodeBgBrush => Res("InlineCodeBgBrush", FallbackInlineCodeBgBrush);
        private static Brush InlineCodeFgBrush => Res("InlineCodeFgBrush", FallbackInlineCodeFgBrush);
        private static Brush CodeCardBgBrush => Res("CodeCardBgBrush", FallbackCodeCardBgBrush);
        private static Brush CodeHeaderBgBrush => Res("CodeHeaderBgBrush", FallbackCodeHeaderBgBrush);
        private static Brush CodeBorderBrush => Res("BorderSubtleBrush", FallbackCodeBorderBrush);
        private static Brush CodeTextBrush => Res("CodeTextBrush", FallbackCodeTextBrush);
        private static Brush MutedBrush => Res("TextMutedBrush", FallbackMutedBrush);

        private static readonly Brush FallbackNormalBrush = CreateBrush(0xE2, 0xE8, 0xF0);
        private static readonly Brush FallbackBoldBrush = CreateBrush(0xF8, 0xFA, 0xFC);
        private static readonly Brush FallbackItalicBrush = CreateBrush(0xCB, 0xD5, 0xE1);
        private static readonly Brush FallbackHeadingCyanBrush = CreateBrush(0x38, 0xBD, 0xF8);
        private static readonly Brush FallbackAccentBlueBrush = CreateBrush(0x60, 0xA5, 0xFA);
        private static readonly Brush FallbackInlineCodeBgBrush = CreateBrush(0x28, 0x3B, 0x82, 0xF6);
        private static readonly Brush FallbackInlineCodeFgBrush = CreateBrush(0x7D, 0xD3, 0xFC);
        private static readonly Brush FallbackCodeCardBgBrush = CreateBrush(0x0B, 0x0D, 0x13);
        private static readonly Brush FallbackCodeHeaderBgBrush = CreateBrush(0x14, 0x18, 0x24);
        private static readonly Brush FallbackCodeBorderBrush = CreateBrush(0x22, 0xFF, 0xFF, 0xFF);
        private static readonly Brush FallbackCodeTextBrush = CreateBrush(0xE2, 0xE8, 0xF0);
        private static readonly Brush FallbackMutedBrush = CreateBrush(0x94, 0xA3, 0xB8);

        private static readonly FontFamily BodyFont = new FontFamily("Segoe UI Variable Text, Segoe UI");
        private static readonly FontFamily MonoFont = new FontFamily("Cascadia Mono, Consolas, Courier New");

        private static Brush CreateBrush(byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
            brush.Freeze();
            return brush;
        }

        private static Brush CreateBrush(byte a, byte r, byte g, byte b)
        {
            var brush = new SolidColorBrush(Color.FromArgb(a, r, g, b));
            brush.Freeze();
            return brush;
        }

        private static readonly Regex InlineRegex = new Regex(
            @"(\*\*(?<bold>.*?)\*\*)|(`(?<code>.*?)`)|(\*(?<italic>.*?)\*)",
            RegexOptions.Compiled);

        private static readonly Regex NumberedListRegex = new Regex(
            @"^(\d+)\.\s+(.*)$",
            RegexOptions.Compiled);

        private static readonly Regex BulletListRegex = new Regex(
            @"^[-*•]\s+(.*)$",
            RegexOptions.Compiled);

        private static void OnMarkdownChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is StackPanel panel)
                Render(panel, e.NewValue as string ?? string.Empty);
        }

        public static void Render(StackPanel panel, string markdown)
        {
            panel.Children.Clear();
            if (string.IsNullOrWhiteSpace(markdown)) return;

            string[] lines = markdown.Split(new[] { "\r\n", "\r", "\n" }, StringSplitOptions.None);
            bool inCodeBlock = false;
            string codeLang = "code";
            var codeBuffer = new List<string>();

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                string trimmed = line.Trim();

                if (trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    if (inCodeBlock)
                    {
                        panel.Children.Add(CreateCodeBlock(string.Join(Environment.NewLine, codeBuffer), codeLang));
                        codeBuffer.Clear();
                        inCodeBlock = false;
                        codeLang = "code";
                    }
                    else
                    {
                        inCodeBlock = true;
                        string lang = trimmed.Substring(3).Trim();
                        codeLang = string.IsNullOrEmpty(lang) ? "code" : lang;
                        codeBuffer.Clear();
                    }
                    continue;
                }

                if (inCodeBlock)
                {
                    codeBuffer.Add(line);
                    continue;
                }

                if (string.IsNullOrWhiteSpace(trimmed))
                {
                    panel.Children.Add(new FrameworkElement { Height = 6 });
                    continue;
                }

                if (trimmed.StartsWith("### ", StringComparison.Ordinal))
                {
                    var heading = new TextBlock
                    {
                        FontFamily = BodyFont,
                        FontSize = 14.5,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = HeadingCyanBrush,
                        Margin = new Thickness(0, 10, 0, 4),
                        TextWrapping = TextWrapping.Wrap
                    };
                    AddInlines(heading, trimmed.Substring(4).Trim());
                    panel.Children.Add(heading);
                    continue;
                }

                if (trimmed.StartsWith("## ", StringComparison.Ordinal))
                {
                    var heading = new TextBlock
                    {
                        FontFamily = BodyFont,
                        FontSize = 16,
                        FontWeight = FontWeights.Bold,
                        Foreground = BoldBrush,
                        Margin = new Thickness(0, 12, 0, 5),
                        TextWrapping = TextWrapping.Wrap
                    };
                    AddInlines(heading, trimmed.Substring(3).Trim());
                    panel.Children.Add(heading);
                    continue;
                }

                if (trimmed.StartsWith("# ", StringComparison.Ordinal))
                {
                    var heading = new TextBlock
                    {
                        FontFamily = BodyFont,
                        FontSize = 17.5,
                        FontWeight = FontWeights.Bold,
                        Foreground = BoldBrush,
                        Margin = new Thickness(0, 13, 0, 6),
                        TextWrapping = TextWrapping.Wrap
                    };
                    AddInlines(heading, trimmed.Substring(2).Trim());
                    panel.Children.Add(heading);
                    continue;
                }

                var numMatch = NumberedListRegex.Match(trimmed);
                if (numMatch.Success)
                {
                    var dock = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
                    var prefix = new TextBlock
                    {
                        Text = $"{numMatch.Groups[1].Value}.",
                        FontFamily = BodyFont,
                        FontWeight = FontWeights.SemiBold,
                        Foreground = AccentBlueBrush,
                        Width = 24,
                        VerticalAlignment = VerticalAlignment.Top,
                        FontSize = 13.5
                    };
                    DockPanel.SetDock(prefix, Dock.Left);
                    dock.Children.Add(prefix);

                    var text = new TextBlock
                    {
                        FontFamily = BodyFont,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13.5,
                        LineHeight = 21
                    };
                    AddInlines(text, numMatch.Groups[2].Value);
                    dock.Children.Add(text);

                    panel.Children.Add(dock);
                    continue;
                }

                var bulletMatch = BulletListRegex.Match(trimmed);
                if (bulletMatch.Success)
                {
                    var dock = new DockPanel { Margin = new Thickness(0, 2.5, 0, 2.5) };
                    var bullet = new TextBlock
                    {
                        Text = "▪",
                        FontFamily = BodyFont,
                        Foreground = HeadingCyanBrush,
                        Width = 18,
                        VerticalAlignment = VerticalAlignment.Top,
                        FontSize = 12,
                        Margin = new Thickness(2, 2, 0, 0)
                    };
                    DockPanel.SetDock(bullet, Dock.Left);
                    dock.Children.Add(bullet);

                    var text = new TextBlock
                    {
                        FontFamily = BodyFont,
                        TextWrapping = TextWrapping.Wrap,
                        FontSize = 13.5,
                        LineHeight = 21
                    };
                    AddInlines(text, bulletMatch.Groups[1].Value);
                    dock.Children.Add(text);

                    panel.Children.Add(dock);
                    continue;
                }

                var para = new TextBlock
                {
                    FontFamily = BodyFont,
                    TextWrapping = TextWrapping.Wrap,
                    FontSize = 13.5,
                    LineHeight = 21.5,
                    Margin = new Thickness(0, 2, 0, 3)
                };
                AddInlines(para, trimmed);
                panel.Children.Add(para);
            }

            if (inCodeBlock && codeBuffer.Count > 0)
                panel.Children.Add(CreateCodeBlock(string.Join(Environment.NewLine, codeBuffer), codeLang));
        }

        private static UIElement CreateCodeBlock(string code, string language)
        {
            var card = new Border
            {
                Background = CodeCardBgBrush,
                BorderBrush = CodeBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(10),
                Margin = new Thickness(0, 7, 0, 7),
                ClipToBounds = true
            };

            var stack = new StackPanel();

            var header = new Border
            {
                Background = CodeHeaderBgBrush,
                BorderBrush = CodeBorderBrush,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 6, 8, 6)
            };

            var dock = new DockPanel();
            var langText = new TextBlock
            {
                Text = language,
                FontFamily = MonoFont,
                FontSize = 11,
                Foreground = MutedBrush,
                VerticalAlignment = VerticalAlignment.Center
            };
            DockPanel.SetDock(langText, Dock.Left);

            var copyBtn = new Button
            {
                Content = "Copy",
                FontFamily = BodyFont,
                FontSize = 11,
                Foreground = MutedBrush,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(8, 2, 8, 2),
                Cursor = Cursors.Hand
            };
            copyBtn.Click += (_, _) =>
            {
                try
                {
                    Clipboard.SetText(code);
                    copyBtn.Content = "Copied!";
                }
                catch { }
            };
            DockPanel.SetDock(copyBtn, Dock.Right);

            dock.Children.Add(langText);
            dock.Children.Add(copyBtn);
            header.Child = dock;
            stack.Children.Add(header);

            var textBox = new TextBox
            {
                Text = code,
                IsReadOnly = true,
                FontFamily = MonoFont,
                FontSize = 12.5,
                Foreground = CodeTextBrush,
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 10, 12, 11),
                TextWrapping = TextWrapping.Wrap,
                CaretBrush = HeadingCyanBrush,
                Cursor = Cursors.IBeam
            };
            stack.Children.Add(textBox);

            card.Child = stack;
            return card;
        }

        private static void AddInlines(TextBlock textBlock, string text)
        {
            if (string.IsNullOrEmpty(text)) return;

            var matches = InlineRegex.Matches(text);
            int lastIndex = 0;

            foreach (Match match in matches)
            {
                if (match.Index > lastIndex)
                {
                    textBlock.Inlines.Add(new Run(text.Substring(lastIndex, match.Index - lastIndex)) { Foreground = NormalBrush });
                }

                if (match.Groups["bold"].Success)
                {
                    textBlock.Inlines.Add(new Bold(new Run(match.Groups["bold"].Value)) { Foreground = BoldBrush });
                }
                else if (match.Groups["code"].Success)
                {
                    textBlock.Inlines.Add(new Run($" {match.Groups["code"].Value} ")
                    {
                        FontFamily = MonoFont,
                        Background = InlineCodeBgBrush,
                        Foreground = InlineCodeFgBrush,
                        FontSize = 12.5
                    });
                }
                else if (match.Groups["italic"].Success)
                {
                    textBlock.Inlines.Add(new Italic(new Run(match.Groups["italic"].Value)) { Foreground = ItalicBrush });
                }

                lastIndex = match.Index + match.Length;
            }

            if (lastIndex < text.Length)
                textBlock.Inlines.Add(new Run(text.Substring(lastIndex)) { Foreground = NormalBrush });
        }
    }
}
