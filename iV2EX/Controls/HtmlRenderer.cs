using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment;
using VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment;
using Visibility = Microsoft.UI.Xaml.Visibility;
using Windows.ApplicationModel.DataTransfer;
using Windows.Media.Core;
using Windows.UI.Text;
using iV2EX.Model;
using iV2EX.Util;
using iV2EX.Views;

namespace iV2EX.Controls
{
    internal sealed class HtmlRenderResult
    {
        public List<UIElement> Elements { get; } = new();
        public List<RichTextBlock> TextBlocks { get; } = new();
        public List<Action> Cleanups { get; } = new();
    }

    internal static class HtmlRenderer
    {
        private const string BaseUrl = "https://www.v2ex.com";
        private const int AsyncParseThreshold = 1024;
        private const double MinFontSize = 8;

        private static readonly HtmlParser Parser = new();
        private static readonly FontFamily MonospaceFont = new("Consolas");

        private static readonly SolidColorBrush FallbackHyperlinkBrush = new(Colors.RoyalBlue);
        private static readonly SolidColorBrush FallbackQuoteBorderBrush = new(Windows.UI.Color.FromArgb(255, 160, 160, 160));
        private static readonly SolidColorBrush FallbackQuoteBgBrush = new(Windows.UI.Color.FromArgb(28, 128, 128, 128));
        private static readonly SolidColorBrush FallbackCodeBgBrush = new(Windows.UI.Color.FromArgb(40, 128, 128, 128));
        private static readonly SolidColorBrush FallbackDividerBrush = new(Windows.UI.Color.FromArgb(0x60, 0x80, 0x80, 0x80));
        private static readonly SolidColorBrush FallbackCardBgBrush = new(Windows.UI.Color.FromArgb(0x18, 0x80, 0x80, 0x80));
        private static readonly SolidColorBrush FallbackSecondaryTextBrush = new(Windows.UI.Color.FromArgb(0xFF, 0x80, 0x80, 0x80));

        public static ValueTask<HtmlRenderResult> RenderAsync(
            string html,
            double baseFontSize,
            bool isTextSelectionEnabled,
            CancellationToken cancellationToken = default)
        {
            var result = new HtmlRenderResult();
            if (string.IsNullOrEmpty(html) || cancellationToken.IsCancellationRequested)
                return ValueTask.FromResult(result);

            // Fast path: plain text without HTML tags or entities
            if (html.IndexOf('<') < 0 && html.IndexOf('&') < 0)
            {
                var rtb = CreateRichTextBlock(isTextSelectionEnabled);
                rtb.Blocks.Add(new Paragraph { Inlines = { new Run { Text = html } } });
                result.Elements.Add(rtb);
                result.TextBlocks.Add(rtb);
                return ValueTask.FromResult(result);
            }

            // Short HTML: parse synchronously to avoid thread-pool hop & ListView flicker
            if (html.Length < AsyncParseThreshold)
            {
                var doc = Parser.ParseDocument(html);
                BuildFromDocument(doc, result, baseFontSize, isTextSelectionEnabled, cancellationToken);
                return ValueTask.FromResult(result);
            }

            return RenderLargeAsync(html, result, baseFontSize, isTextSelectionEnabled, cancellationToken);
        }

        private static async ValueTask<HtmlRenderResult> RenderLargeAsync(
            string html,
            HtmlRenderResult result,
            double baseFontSize,
            bool isTextSelectionEnabled,
            CancellationToken cancellationToken)
        {
            IHtmlDocument doc;
            try
            {
                doc = await Task.Run(() => Parser.ParseDocument(html), cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return result;
            }

            if (cancellationToken.IsCancellationRequested)
                return result;

            BuildFromDocument(doc, result, baseFontSize, isTextSelectionEnabled, cancellationToken);
            return result;
        }

        private static void BuildFromDocument(
            IHtmlDocument doc,
            HtmlRenderResult result,
            double baseFontSize,
            bool isTextSelectionEnabled,
            CancellationToken cancellationToken)
        {
            if (doc.Body == null)
                return;

            var ctx = new RenderContext(
                result,
                ThemePalette.Resolve(),
                baseFontSize > 0 ? baseFontSize : 14,
                isTextSelectionEnabled,
                cancellationToken);

            var builder = new BlockBuilder(ctx);
            var state = new RenderState(ctx.BaseFontSize);

            RenderChildren(doc.Body, builder, state);
            builder.FlushTo(result.Elements);
        }

        private static void RenderChildren(INode parent, BlockBuilder builder, RenderState state)
        {
            foreach (var child in parent.ChildNodes)
            {
                if (builder.Context.CancellationToken.IsCancellationRequested)
                    return;
                RenderNode(child, builder, state);
            }
        }

        private static void RenderNode(INode node, BlockBuilder builder, RenderState state)
        {
            switch (node.NodeName)
            {
                case "#text":
                    RenderText(node.TextContent, builder, state);
                    break;

                // --- Block-level headings & paragraphs ---
                case "H1":
                case "H2":
                case "H3":
                case "H4":
                case "H5":
                case "H6":
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph();
                    var level = node.NodeName[1] - '0';
                    var headingSize = Math.Max(builder.Context.BaseFontSize, 30 - level * 3);
                    builder.EnsureParagraphMargin(new Thickness(0, 6, 0, 4));
                    state.BoldDepth++;
                    state.PushFontSize(headingSize);
                    RenderChildren(node, builder, state);
                    state.PopFontSize();
                    state.BoldDepth--;
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph();
                    break;

                case "P":
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph();
                    RenderChildren(node, builder, state);
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph(new Thickness(0, 0, 0, 6));
                    break;

                case "DIV":
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph();
                    RenderChildren(node, builder, state);
                    if (!state.SuppressBlockFlush)
                        builder.FlushParagraph();
                    break;

                case "BLOCKQUOTE":
                    RenderBlockquote(node, builder, state);
                    break;

                case "PRE":
                    RenderPre(node, builder, state);
                    break;

                case "UL":
                case "OL":
                    RenderList(node, builder, state);
                    break;

                case "LI":
                    builder.FlushParagraph();
                    state.SuppressBlockFlushDepth++;
                    RenderChildren(node, builder, state);
                    state.SuppressBlockFlushDepth--;
                    builder.FlushParagraph();
                    break;

                case "BR":
                    builder.AddInline(new LineBreak(), state);
                    break;

                case "TABLE":
                    RenderTable(node, builder);
                    break;

                case "HR":
                    builder.AddBlockElement(new Border
                    {
                        Height = 1,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        Background = builder.Context.Palette.DividerBrush,
                        Margin = new Thickness(0, 8, 0, 8)
                    });
                    break;

                case "VIDEO":
                    RenderVideo(node, builder);
                    break;

                case "IMG":
                    RenderImage(node as IHtmlImageElement, builder);
                    break;

                // --- Inline formatting elements ---
                case "STRONG":
                case "B":
                    state.BoldDepth++;
                    RenderChildren(node, builder, state);
                    state.BoldDepth--;
                    break;

                case "EM":
                case "I":
                    state.ItalicDepth++;
                    RenderChildren(node, builder, state);
                    state.ItalicDepth--;
                    break;

                case "U":
                    state.UnderlineDepth++;
                    RenderChildren(node, builder, state);
                    state.UnderlineDepth--;
                    break;

                case "S":
                case "DEL":
                case "STRIKE":
                    state.StrikethroughDepth++;
                    RenderChildren(node, builder, state);
                    state.StrikethroughDepth--;
                    break;

                case "CODE":
                case "TT":
                case "KBD":
                case "SAMP":
                    state.MonospaceDepth++;
                    RenderChildren(node, builder, state);
                    state.MonospaceDepth--;
                    break;

                case "SUP":
                case "SUB":
                    state.PushFontSize(Math.Max(MinFontSize, state.CurrentFontSize - 4));
                    RenderChildren(node, builder, state);
                    state.PopFontSize();
                    break;

                case "A":
                    RenderAnchor(node as IHtmlAnchorElement, builder, state);
                    break;

                // --- Passthrough containers ---
                case "#document":
                case "HTML":
                case "HEAD":
                case "BODY":
                    RenderChildren(node, builder, state);
                    break;

                case "SPAN":
                case "FONT":
                    if (node is IElement spanEl && TryAddDecodedEmail(spanEl, builder, state))
                        break;
                    RenderChildren(node, builder, state);
                    break;

                case "SCRIPT":
                case "STYLE":
                case "NOSCRIPT":
                    // Ignore non-visual elements
                    break;

                default:
                    if (IsBlockTag(node.NodeName))
                    {
                        if (!state.SuppressBlockFlush)
                            builder.FlushParagraph();
                        RenderChildren(node, builder, state);
                        if (!state.SuppressBlockFlush)
                            builder.FlushParagraph();
                    }
                    else
                    {
                        RenderChildren(node, builder, state);
                    }
                    break;
            }
        }

        private static void RenderText(string text, BlockBuilder builder, RenderState state)
        {
            if (string.IsNullOrEmpty(text))
                return;

            if (state.InPreBlock)
            {
                var normalized = text.IndexOf('\r') >= 0
                    ? text.Replace("\r\n", "\n").Replace("\r", "\n")
                    : text;
                var lines = normalized.Split('\n');
                for (var i = 0; i < lines.Length; i++)
                {
                    if (lines[i].Length > 0)
                        builder.AddInline(state.CreateRun(lines[i]), state);
                    if (i < lines.Length - 1)
                        builder.AddInline(new LineBreak(), state);
                }
                return;
            }

            var collapsed = CollapseWhitespace(text);
            if (collapsed.Length == 0)
                return;

            // Drop leading whitespace at the start of an empty paragraph (unless inside a hyperlink)
            if (builder.CurrentParagraph.Inlines.Count == 0 && !state.InHyperlink)
            {
                collapsed = collapsed.TrimStart(' ');
                if (collapsed.Length == 0)
                    return;
            }

            builder.AddInline(state.CreateRun(collapsed), state);
        }

        private static string CollapseWhitespace(string text)
        {
            var needsCollapse = false;
            var prevSpace = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is '\n' or '\r' or '\t' or '\f')
                {
                    needsCollapse = true;
                    break;
                }
                if (c == ' ')
                {
                    if (prevSpace)
                    {
                        needsCollapse = true;
                        break;
                    }
                    prevSpace = true;
                }
                else
                {
                    prevSpace = false;
                }
            }

            if (!needsCollapse)
                return text;

            var sb = new StringBuilder(text.Length);
            prevSpace = false;
            for (var i = 0; i < text.Length; i++)
            {
                var c = text[i];
                if (c is ' ' or '\n' or '\r' or '\t' or '\f')
                {
                    if (!prevSpace)
                    {
                        sb.Append(' ');
                        prevSpace = true;
                    }
                }
                else
                {
                    sb.Append(c);
                    prevSpace = false;
                }
            }
            return sb.ToString();
        }

        private static void RenderBlockquote(INode node, BlockBuilder builder, RenderState state)
        {
            var innerBuilder = new BlockBuilder(builder.Context);
            var innerState = state.CloneForSubBlock();
            RenderChildren(node, innerBuilder, innerState);

            var innerElements = new List<UIElement>();
            innerBuilder.FlushTo(innerElements);
            if (innerElements.Count == 0)
                return;

            UIElement content;
            if (innerElements.Count == 1)
            {
                content = innerElements[0];
            }
            else
            {
                var stack = new StackPanel { Spacing = 4 };
                foreach (var el in innerElements)
                    stack.Children.Add(el);
                content = stack;
            }

            var palette = builder.Context.Palette;
            builder.AddBlockElement(new Border
            {
                BorderThickness = new Thickness(3, 0, 0, 0),
                BorderBrush = palette.QuoteBorderBrush,
                Background = palette.QuoteBackgroundBrush,
                Padding = new Thickness(12, 8, 12, 8),
                CornerRadius = new CornerRadius(0, 6, 6, 0),
                Child = content,
                Margin = new Thickness(0, 6, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch
            });
        }

        private static void RenderPre(INode node, BlockBuilder builder, RenderState state)
        {
            var rawText = (node.TextContent ?? "")
                .Replace("\r\n", "\n")
                .Replace("\r", "\n")
                .TrimEnd('\n');

            if (rawText.Length > 0 && rawText[0] == '\n')
                rawText = rawText.Substring(1);

            if (rawText.Length == 0)
                return;

            var codeBlock = CreateRichTextBlock(builder.Context.IsTextSelectionEnabled);
            codeBlock.FontFamily = MonospaceFont;
            codeBlock.TextWrapping = TextWrapping.NoWrap;

            var para = new Paragraph();
            var lines = rawText.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Length > 0)
                    para.Inlines.Add(new Run { Text = lines[i] });
                if (i < lines.Length - 1)
                    para.Inlines.Add(new LineBreak());
            }
            codeBlock.Blocks.Add(para);
            builder.Context.Result.TextBlocks.Add(codeBlock);

            var scrollViewer = new ScrollViewer
            {
                Content = codeBlock,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                Padding = new Thickness(12, 10, 44, 10)
            };

            var copyIcon = new FontIcon { Glyph = "\uE8C8", FontSize = 12 };
            var copyButton = new Button
            {
                Content = copyIcon,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0),
                Padding = new Thickness(6),
                MinWidth = 0,
                MinHeight = 0,
                Background = new SolidColorBrush(Colors.Transparent),
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(4),
                Opacity = 0.7
            };
            ToolTipService.SetToolTip(copyButton, "复制代码");

            copyButton.Click += async (_, _) =>
            {
                try
                {
                    var pkg = new DataPackage();
                    pkg.SetText(rawText);
                    Clipboard.SetContent(pkg);
                    copyIcon.Glyph = "\uE73E";
                    await Task.Delay(1200);
                    copyIcon.Glyph = "\uE8C8";
                }
                catch
                {
                    // Ignore clipboard access errors
                }
            };

            var container = new Grid
            {
                Children = { scrollViewer, copyButton }
            };

            builder.AddBlockElement(new Border
            {
                Background = builder.Context.Palette.CodeBackgroundBrush,
                CornerRadius = new CornerRadius(6),
                Child = container,
                Margin = new Thickness(0, 6, 0, 6),
                HorizontalAlignment = HorizontalAlignment.Stretch
            });
        }

        private static void RenderList(INode node, BlockBuilder builder, RenderState state)
        {
            builder.FlushParagraph();
            var isOrdered = node.NodeName == "OL";
            state.ListDepth++;
            var indent = 20 * state.ListDepth;
            var itemIndex = 0;

            foreach (var child in node.ChildNodes)
            {
                if (child.NodeName != "LI")
                    continue;

                itemIndex++;
                var prefix = isOrdered ? $"{itemIndex}. " : "\u2022 ";
                var liMargin = new Thickness(indent, 0, 0, 2);

                builder.BeginParagraph(liMargin, textIndent: -16);
                builder.CurrentParagraph.Inlines.Add(new Run { Text = prefix });

                // Render children of LI in document order; nested UL/OL flush the current LI paragraph first
                foreach (var liChild in child.ChildNodes)
                {
                    if (builder.Context.CancellationToken.IsCancellationRequested)
                        break;

                    if (liChild.NodeName is "UL" or "OL")
                    {
                        builder.FlushParagraph();
                        RenderList(liChild, builder, state);
                        builder.BeginParagraph(new Thickness(indent, 0, 0, 2));
                    }
                    else
                    {
                        state.SuppressBlockFlushDepth++;
                        RenderNode(liChild, builder, state);
                        state.SuppressBlockFlushDepth--;
                    }
                }

                builder.FlushParagraph();
            }

            state.ListDepth--;
        }

        private static void RenderAnchor(IHtmlAnchorElement anchor, BlockBuilder builder, RenderState state)
        {
            if (anchor == null)
                return;

            if (TryAddDecodedEmail(anchor, builder, state))
                return;

            var link = BuildHyperlink(anchor, builder.Context.Palette);
            if (link == null)
            {
                var fallback = anchor.TextContent;
                if (string.IsNullOrEmpty(fallback))
                    fallback = anchor.Href ?? "";
                if (fallback.Length > 0)
                    builder.AddInline(state.CreateRun(fallback), state);
                return;
            }

            state.PushHyperlink(link);
            RenderChildren(anchor, builder, state);
            state.PopHyperlink();

            if (link.Inlines.Count > 0)
                builder.CurrentParagraph.Inlines.Add(link);
        }

        private static Hyperlink BuildHyperlink(IHtmlAnchorElement anchor, ThemePalette palette)
        {
            var href = NormalizeUrl(anchor.Href);
            if (string.IsNullOrEmpty(href))
                return null;

            if (!Uri.TryCreate(href, UriKind.Absolute, out var hrefUri))
                return null;

            if (hrefUri.Scheme is not ("http" or "https" or "mailto"))
                return null;

            var hyperlink = new Hyperlink
            {
                UnderlineStyle = UnderlineStyle.None,
                Foreground = palette.HyperlinkBrush
            };

            if (hrefUri.Host is "www.v2ex.com" or "v2ex.com")
            {
                var segments = hrefUri.Segments;
                if (segments.Length >= 3)
                {
                    var section = segments[1];
                    var target = Uri.UnescapeDataString(segments[2].TrimEnd('/'));

                    if (section.Equals("member/", StringComparison.OrdinalIgnoreCase) && target.Length > 0)
                    {
                        hyperlink.Click += (_, _) =>
                            PageStack.Next("Right", "Right", typeof(MemberView), target);
                        return hyperlink;
                    }

                    if (section.Equals("t/", StringComparison.OrdinalIgnoreCase) && int.TryParse(target, out var topicId))
                    {
                        hyperlink.Click += (_, _) =>
                            PageStack.Next("Right", "Right", typeof(RepliesAndTopicView), topicId);
                        return hyperlink;
                    }

                    if (section.Equals("go/", StringComparison.OrdinalIgnoreCase) && target.Length > 0)
                    {
                        hyperlink.Click += (_, _) =>
                            PageStack.Next("Right", "Right", typeof(OneNodeTopicsView),
                                new NodeModel { Name = target, Title = target });
                        return hyperlink;
                    }
                }
            }

            hyperlink.NavigateUri = hrefUri;
            return hyperlink;
        }

        private static void RenderTable(INode table, BlockBuilder builder)
        {
            var rows = new List<INode>();
            CollectTableRows(table, rows);
            if (rows.Count == 0)
                return;

            // Pre-extract cells and compute grid dimensions with colspan/rowspan support
            var rowCells = new List<List<IElement>>(rows.Count);
            var maxCols = 0;

            foreach (var row in rows)
            {
                var cells = new List<IElement>();
                foreach (var child in row.ChildNodes)
                {
                    if (child is IElement el && el.NodeName is "TD" or "TH")
                        cells.Add(el);
                }
                rowCells.Add(cells);
            }

            // Track occupied slots for rowspan/colspan placement
            var occupied = new HashSet<(int Row, int Col)>();
            var placements = new List<(IElement Cell, int Row, int Col, int RowSpan, int ColSpan)>();

            for (var r = 0; r < rowCells.Count; r++)
            {
                var col = 0;
                foreach (var cell in rowCells[r])
                {
                    while (occupied.Contains((r, col)))
                        col++;

                    var colSpan = ParseSpan(cell.GetAttribute("colspan"), max: 20);
                    var rowSpan = ParseSpan(cell.GetAttribute("rowspan"), max: rowCells.Count - r);

                    placements.Add((cell, r, col, rowSpan, colSpan));

                    for (var dr = 0; dr < rowSpan; dr++)
                    {
                        for (var dc = 0; dc < colSpan; dc++)
                            occupied.Add((r + dr, col + dc));
                    }

                    col += colSpan;
                    if (col > maxCols)
                        maxCols = col;
                }
            }

            if (maxCols == 0)
                return;

            var palette = builder.Context.Palette;
            var grid = new Grid
            {
                BorderBrush = palette.DividerBrush,
                BorderThickness = new Thickness(1, 1, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch
            };

            for (var r = 0; r < rowCells.Count; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var c = 0; c < maxCols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            foreach (var (cell, r, c, rowSpan, colSpan) in placements)
            {
                var isHeader = cell.NodeName == "TH";
                var cellBuilder = new BlockBuilder(builder.Context);
                var cellState = new RenderState(builder.Context.BaseFontSize);
                if (isHeader)
                    cellState.BoldDepth++;

                RenderChildren(cell, cellBuilder, cellState);

                var cellElements = new List<UIElement>();
                cellBuilder.FlushTo(cellElements);

                UIElement cellContent;
                if (cellElements.Count == 0)
                {
                    cellContent = new TextBlock();
                }
                else if (cellElements.Count == 1)
                {
                    cellContent = cellElements[0];
                }
                else
                {
                    var stack = new StackPanel { Spacing = 2 };
                    foreach (var el in cellElements)
                        stack.Children.Add(el);
                    cellContent = stack;
                }

                var border = new Border
                {
                    Child = cellContent,
                    Padding = new Thickness(8, 5, 8, 5),
                    BorderBrush = palette.DividerBrush,
                    BorderThickness = new Thickness(0, 0, 1, 1)
                };

                if (isHeader)
                    border.Background = palette.CodeBackgroundBrush;

                Grid.SetRow(border, r);
                Grid.SetColumn(border, c);
                if (rowSpan > 1)
                    Grid.SetRowSpan(border, rowSpan);
                if (colSpan > 1)
                    Grid.SetColumnSpan(border, colSpan);

                grid.Children.Add(border);
            }

            var scrollViewer = new ScrollViewer
            {
                Content = grid,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
                HorizontalScrollMode = ScrollMode.Auto,
                VerticalScrollMode = ScrollMode.Disabled,
                Margin = new Thickness(0, 6, 0, 6)
            };

            builder.AddBlockElement(scrollViewer);
        }

        private static int ParseSpan(string value, int max)
        {
            if (int.TryParse(value, out var n) && n > 1)
                return Math.Min(n, Math.Max(1, max));
            return 1;
        }

        private static void CollectTableRows(INode node, List<INode> rows)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeName == "TR")
                    rows.Add(child);
                else if (child.NodeName is "THEAD" or "TBODY" or "TFOOT")
                    CollectTableRows(child, rows);
            }
        }

        private static void RenderImage(IHtmlImageElement img, BlockBuilder builder)
        {
            if (img == null)
                return;

            var source = NormalizeUrl(img.Source);
            if (string.IsNullOrEmpty(source) ||
                !Uri.TryCreate(source, UriKind.Absolute, out var imgUri) ||
                imgUri.Scheme is not ("http" or "https"))
                return;

            var ct = builder.Context.CancellationToken;
            var palette = builder.Context.Palette;

            var bitmap = new Image { Stretch = Stretch.None };
            var viewBox = new Viewbox
            {
                Child = bitmap,
                StretchDirection = StretchDirection.DownOnly,
                Visibility = Visibility.Collapsed
            };

            var container = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 4, 0, 4),
                Children = { viewBox }
            };

            bitmap.Tapped += (_, s) =>
            {
                s.Handled = true;
                PageStack.Next("Right", "Right", typeof(ImageViewerPage), source);
            };

            ProgressRing loadingRing = null;
            StackPanel loadingPanel = null;
            Button retryButton = null;
            var loading = 0;

            void EnsureLoadingUi()
            {
                if (loadingPanel != null)
                    return;
                loadingRing = new ProgressRing { Width = 16, Height = 16 };
                loadingPanel = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Spacing = 8,
                    Padding = new Thickness(10, 6, 10, 6),
                    Background = palette.CardBackgroundBrush,
                    CornerRadius = new CornerRadius(6),
                    Children =
                    {
                        loadingRing,
                        new TextBlock
                        {
                            Text = "图片加载中...",
                            FontSize = 12,
                            VerticalAlignment = VerticalAlignment.Center,
                            Foreground = palette.SecondaryTextBrush
                        }
                    }
                };
                container.Children.Insert(0, loadingPanel);
            }

            void EnsureRetryUi()
            {
                if (retryButton != null)
                    return;
                retryButton = new Button
                {
                    Content = "图片加载失败，点击重试",
                    FontSize = 12,
                    Padding = new Thickness(10, 6, 10, 6)
                };
                retryButton.Click += (_, _) =>
                {
                    ImageBytesCache.Remove(source);
                    _ = LoadAsync(CancellationToken.None);
                };
                container.Children.Add(retryButton);
            }

            void SetVisualState(bool isLoading, bool isError)
            {
                if (isLoading)
                    EnsureLoadingUi();
                if (isError)
                    EnsureRetryUi();

                if (loadingRing != null)
                    loadingRing.IsActive = isLoading;
                if (loadingPanel != null)
                    loadingPanel.Visibility = isLoading ? Visibility.Visible : Visibility.Collapsed;
                if (retryButton != null)
                    retryButton.Visibility = isError ? Visibility.Visible : Visibility.Collapsed;
                viewBox.Visibility = !isLoading && !isError ? Visibility.Visible : Visibility.Collapsed;
            }

            async Task LoadAsync(CancellationToken loadToken)
            {
                if (bitmap.Source != null || Interlocked.CompareExchange(ref loading, 1, 0) != 0)
                    return;

                var hasL1 = ImageBytesCache.TryGet(source, out var cachedBytes);
                if (!hasL1)
                    SetVisualState(isLoading: true, isError: false);

                try
                {
                    var bytes = hasL1
                        ? cachedBytes
                        : await ImageBytesCache.GetOrDownloadAsync(source, loadToken);

                    if (loadToken.IsCancellationRequested)
                        return;

                    if (bytes == null)
                    {
                        SetVisualState(isLoading: false, isError: true);
                        return;
                    }

                    ImageSource imgSource;
                    try
                    {
                        imgSource = await GetBitmapFromUrl.GetBitmapFromBytes(bytes);
                    }
                    catch
                    {
                        ImageBytesCache.Remove(source);
                        imgSource = null;
                    }

                    if (loadToken.IsCancellationRequested)
                        return;

                    if (imgSource == null)
                    {
                        SetVisualState(isLoading: false, isError: true);
                        return;
                    }

                    bitmap.Source = imgSource;
                    SetVisualState(isLoading: false, isError: false);
                }
                catch (OperationCanceledException)
                {
                    // Cancelled by container recycle or page navigation
                }
                catch
                {
                    if (!loadToken.IsCancellationRequested)
                        SetVisualState(isLoading: false, isError: true);
                }
                finally
                {
                    Interlocked.Exchange(ref loading, 0);
                }
            }

            builder.AddBlockElement(container);
            _ = LoadAsync(ct);
        }

        private static void RenderVideo(INode videoNode, BlockBuilder builder)
        {
            string src = null;
            if (videoNode is IElement videoEl)
                src = videoEl.GetAttribute("src");

            if (string.IsNullOrEmpty(src))
            {
                foreach (var child in videoNode.ChildNodes)
                {
                    if (child.NodeName == "SOURCE" && child is IElement srcEl)
                    {
                        src = srcEl.GetAttribute("src");
                        if (!string.IsNullOrEmpty(src))
                            break;
                    }
                }
            }

            src = NormalizeUrl(src);
            if (string.IsNullOrEmpty(src) || !Uri.TryCreate(src, UriKind.Absolute, out var videoUri))
                return;

            var mediaSource = MediaSource.CreateFromUri(videoUri);
            var mediaElement = new MediaPlayerElement
            {
                Source = mediaSource,
                AreTransportControlsEnabled = true,
                AutoPlay = false,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                Stretch = Stretch.Uniform
            };
            mediaElement.TransportControls.ShowAndHideAutomatically = true;
            mediaElement.TransportControls.IsCompact = true;

            builder.Context.Result.Cleanups.Add(() =>
            {
                try
                {
                    mediaElement.MediaPlayer?.Pause();
                    mediaElement.Source = null;
                    mediaElement.SetMediaPlayer(null);
                    mediaSource.Dispose();
                }
                catch
                {
                    // Ignore disposal errors
                }
            });

            var container = new Grid
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Height = 400,
                Margin = new Thickness(0, 6, 0, 6),
                Children = { mediaElement }
            };

            builder.AddBlockElement(container);
        }

        private static bool TryAddDecodedEmail(IElement element, BlockBuilder builder, RenderState state)
        {
            var encoded = element.GetAttribute("data-cfemail");
            if (string.IsNullOrEmpty(encoded) || encoded.Length < 4 || encoded.Length % 2 != 0)
                return false;

            try
            {
                var key = Convert.ToByte(encoded.Substring(0, 2), 16);
                var chars = new char[(encoded.Length - 2) / 2];
                for (var i = 0; i < chars.Length; i++)
                    chars[i] = (char)(Convert.ToByte(encoded.Substring(2 + i * 2, 2), 16) ^ key);
                builder.AddInline(state.CreateRun(new string(chars)), state);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string NormalizeUrl(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            var url = raw.Trim();
            if (url.StartsWith("about:///", StringComparison.Ordinal))
                return BaseUrl + url.Substring("about://".Length);
            if (url.StartsWith("about://", StringComparison.Ordinal))
                return "https://" + url.Substring("about://".Length);
            if (url.StartsWith("about:", StringComparison.Ordinal))
                return "https:" + url.Substring("about:".Length);
            if (url.StartsWith("//", StringComparison.Ordinal))
                return "https:" + url;
            if (url.StartsWith("/", StringComparison.Ordinal))
                return BaseUrl + url;

            return url;
        }

        private static bool IsBlockTag(string name) => name is
            "TR" or "TD" or "TH" or
            "SECTION" or "ARTICLE" or "HEADER" or "FOOTER" or
            "NAV" or "ASIDE" or "FORM" or "FIELDSET" or "FIGURE" or "FIGCAPTION" or "MAIN";

        private static RichTextBlock CreateRichTextBlock(bool isTextSelectionEnabled) => new()
        {
            TextWrapping = TextWrapping.Wrap,
            IsTextSelectionEnabled = isTextSelectionEnabled
        };

        private static Brush GetThemeBrush(string key, SolidColorBrush fallback)
        {
            if (Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Brush brush)
                return brush;
            return fallback;
        }

        private readonly struct ThemePalette
        {
            public Brush HyperlinkBrush { get; init; }
            public Brush QuoteBorderBrush { get; init; }
            public Brush QuoteBackgroundBrush { get; init; }
            public Brush CodeBackgroundBrush { get; init; }
            public Brush DividerBrush { get; init; }
            public Brush CardBackgroundBrush { get; init; }
            public Brush SecondaryTextBrush { get; init; }

            public static ThemePalette Resolve() => new()
            {
                HyperlinkBrush = GetThemeBrush("AppHyperlinkBrush", FallbackHyperlinkBrush),
                QuoteBorderBrush = GetThemeBrush("AppQuoteBorderBrush", FallbackQuoteBorderBrush),
                QuoteBackgroundBrush = GetThemeBrush("AppQuoteBackgroundBrush", FallbackQuoteBgBrush),
                CodeBackgroundBrush = GetThemeBrush("AppCodeBackgroundBrush", FallbackCodeBgBrush),
                DividerBrush = GetThemeBrush("DividerStrokeColorDefaultBrush", FallbackDividerBrush),
                CardBackgroundBrush = GetThemeBrush("CardBackgroundFillColorDefaultBrush", FallbackCardBgBrush),
                SecondaryTextBrush = GetThemeBrush("TextFillColorSecondaryBrush", FallbackSecondaryTextBrush)
            };
        }

        private sealed class RenderContext
        {
            public HtmlRenderResult Result { get; }
            public ThemePalette Palette { get; }
            public double BaseFontSize { get; }
            public bool IsTextSelectionEnabled { get; }
            public CancellationToken CancellationToken { get; }

            public RenderContext(
                HtmlRenderResult result,
                ThemePalette palette,
                double baseFontSize,
                bool isTextSelectionEnabled,
                CancellationToken cancellationToken)
            {
                Result = result;
                Palette = palette;
                BaseFontSize = baseFontSize;
                IsTextSelectionEnabled = isTextSelectionEnabled;
                CancellationToken = cancellationToken;
            }
        }

        private sealed class BlockBuilder
        {
            private readonly List<UIElement> _elements = new();
            private readonly List<Paragraph> _pendingParagraphs = new();

            public RenderContext Context { get; }
            public Paragraph CurrentParagraph { get; private set; } = new();

            public BlockBuilder(RenderContext context)
            {
                Context = context;
            }

            public void BeginParagraph(Thickness margin, double textIndent = 0)
            {
                FlushParagraph();
                CurrentParagraph = new Paragraph
                {
                    Margin = margin,
                    TextIndent = textIndent
                };
            }

            public void EnsureParagraphMargin(Thickness margin)
            {
                if (CurrentParagraph.Inlines.Count == 0)
                    CurrentParagraph.Margin = margin;
            }

            public void AddInline(Inline inline, RenderState state)
            {
                if (state.InHyperlink)
                    state.CurrentHyperlink.Inlines.Add(inline);
                else
                    CurrentParagraph.Inlines.Add(inline);
            }

            public void FlushParagraph(Thickness? trailingMargin = null)
            {
                if (CurrentParagraph.Inlines.Count > 0)
                {
                    if (trailingMargin.HasValue && CurrentParagraph.Margin == default)
                        CurrentParagraph.Margin = trailingMargin.Value;
                    _pendingParagraphs.Add(CurrentParagraph);
                }
                CurrentParagraph = new Paragraph();
            }

            public void AddBlockElement(UIElement element)
            {
                FlushTextBlock();
                _elements.Add(element);
            }

            public void FlushTo(List<UIElement> destination)
            {
                FlushTextBlock();
                // Trim trailing bottom margin on the very last paragraph of a RichTextBlock
                if (_elements.Count > 0 && _elements[^1] is RichTextBlock lastRtb && lastRtb.Blocks.Count > 0)
                {
                    if (lastRtb.Blocks[^1] is Paragraph lastPara && lastPara.Margin.Bottom > 0)
                    {
                        var m = lastPara.Margin;
                        lastPara.Margin = new Thickness(m.Left, m.Top, m.Right, 0);
                    }
                }
                destination.AddRange(_elements);
            }

            private void FlushTextBlock()
            {
                FlushParagraph();
                if (_pendingParagraphs.Count == 0)
                    return;

                var rtb = CreateRichTextBlock(Context.IsTextSelectionEnabled);
                foreach (var p in _pendingParagraphs)
                    rtb.Blocks.Add(p);
                _pendingParagraphs.Clear();

                _elements.Add(rtb);
                Context.Result.TextBlocks.Add(rtb);
            }
        }

        private sealed class RenderState
        {
            private readonly Stack<double> _fontSizes = new();
            private readonly Stack<Hyperlink> _hyperlinks = new();
            private readonly double _baseFontSize;

            public int BoldDepth { get; set; }
            public int ItalicDepth { get; set; }
            public int UnderlineDepth { get; set; }
            public int StrikethroughDepth { get; set; }
            public int MonospaceDepth { get; set; }
            public int SuppressBlockFlushDepth { get; set; }
            public int InPreDepth { get; set; }
            public int ListDepth { get; set; }

            public bool SuppressBlockFlush => SuppressBlockFlushDepth > 0;
            public bool InPreBlock => InPreDepth > 0;
            public bool InHyperlink => _hyperlinks.Count > 0;
            public Hyperlink CurrentHyperlink => _hyperlinks.Peek();
            public double CurrentFontSize => _fontSizes.Count > 0 ? _fontSizes.Peek() : _baseFontSize;

            public RenderState(double baseFontSize)
            {
                _baseFontSize = baseFontSize;
            }

            public RenderState CloneForSubBlock() => new(_baseFontSize)
            {
                BoldDepth = BoldDepth,
                ItalicDepth = ItalicDepth,
                UnderlineDepth = UnderlineDepth,
                StrikethroughDepth = StrikethroughDepth,
                MonospaceDepth = MonospaceDepth
            };

            public void PushFontSize(double size) => _fontSizes.Push(size);

            public void PopFontSize()
            {
                if (_fontSizes.Count > 0)
                    _fontSizes.Pop();
            }

            public void PushHyperlink(Hyperlink link) => _hyperlinks.Push(link);

            public void PopHyperlink()
            {
                if (_hyperlinks.Count > 0)
                    _hyperlinks.Pop();
            }

            public Run CreateRun(string text)
            {
                var run = new Run { Text = text };

                if (BoldDepth > 0)
                    run.FontWeight = FontWeights.Bold;
                if (ItalicDepth > 0)
                    run.FontStyle = FontStyle.Italic;

                var decorations = TextDecorations.None;
                if (UnderlineDepth > 0)
                    decorations |= TextDecorations.Underline;
                if (StrikethroughDepth > 0)
                    decorations |= TextDecorations.Strikethrough;
                if (decorations != TextDecorations.None)
                    run.TextDecorations = decorations;

                if (MonospaceDepth > 0)
                    run.FontFamily = MonospaceFont;
                if (_fontSizes.Count > 0)
                    run.FontSize = Math.Max(MinFontSize, _fontSizes.Peek());

                return run;
            }
        }
    }
}
