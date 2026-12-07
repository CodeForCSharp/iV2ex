using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Shapes;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Windows.Media.Core;
using iV2EX.Util;
using iV2EX.Views;

namespace iV2EX.Controls
{
    internal static class HtmlRenderer
    {
        private const string BaseUrl = "https://www.v2ex.com";

        private static Brush GetThemeBrush(string key, Windows.UI.Color fallback)
        {
            if (Microsoft.UI.Xaml.Application.Current?.Resources.TryGetValue(key, out var value) == true && value is Brush brush)
                return brush;
            return new SolidColorBrush(fallback);
        }

        public static async Task<List<Paragraph>> Render(string html)
        {
            if (string.IsNullOrEmpty(html))
                return new List<Paragraph>();

            if (html.IndexOf('<') < 0 && html.IndexOf('&') < 0)
                return new List<Paragraph> { new Paragraph { Inlines = { new Run { Text = html } } } };

            var doc = await Task.Run(() => new HtmlParser().ParseDocument(html));

            var paragraphs = new List<Paragraph>();
            var current = new Paragraph();
            var state = new RenderState();
            RenderChildren(doc.Body, ref current, paragraphs, state);

            if (current.Inlines.Count > 0)
                paragraphs.Add(current);

            return paragraphs;
        }

        private static void RenderChildren(INode parent, ref Paragraph current, List<Paragraph> paragraphs, RenderState state)
        {
            foreach (var child in parent.ChildNodes)
                RenderNode(child, ref current, paragraphs, state);
        }

        private static void RenderNode(INode node, ref Paragraph current, List<Paragraph> paragraphs, RenderState state)
        {
            switch (node.NodeName.ToUpperInvariant())
            {
                case "#TEXT":
                    var text = node.TextContent;
                    if (string.IsNullOrEmpty(text))
                        return;
                    if (state.InPreBlock)
                    {
                        var lines = text.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
                        var end = lines.Length;
                        while (end > 0 && lines[end - 1].Length == 0)
                            end--;
                        for (var i = 0; i < end; i++)
                        {
                            if (lines[i].Length > 0)
                            {
                                var run = state.WrapInline(new Run { Text = lines[i] });
                                if (run != null)
                                    current.Inlines.Add(run);
                            }
                            if (i < end - 1)
                                current.Inlines.Add(new LineBreak());
                        }
                    }
                    else
                    {
                        text = text.Replace("\n", "").Replace("\r", "");
                        if (text.Length == 0)
                            return;
                        if (current.Inlines.Count == 0 && !state.InHyperlink && string.IsNullOrWhiteSpace(text))
                            return;
                        var wrapped = state.WrapInline(new Run { Text = text });
                        if (wrapped != null)
                            current.Inlines.Add(wrapped);
                    }
                    break;

                // --- Block-level elements ---
                case "H1":
                case "H2":
                case "H3":
                case "H4":
                case "H5":
                case "H6":
                    if (!state.SuppressBlockFlush)
                        FlushAndReset(ref current, paragraphs);
                    var level = node.NodeName[1] - '0';
                    state.PushBold();
                    state.PushFontSize(30 - level * 3);
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    state.Pop();
                    if (!state.SuppressBlockFlush)
                        FlushAndReset(ref current, paragraphs);
                    break;

                case "P":
                case "DIV":
                    if (!state.SuppressBlockFlush)
                        FlushAndReset(ref current, paragraphs);
                    RenderChildren(node, ref current, paragraphs, state);
                    if (!state.SuppressBlockFlush)
                        FlushAndReset(ref current, paragraphs);
                    break;

                case "BLOCKQUOTE":
                    AddBox(ref current, paragraphs, state, CreateQuoteBox(RenderIsolated(node, state)));
                    break;

                case "PRE":
                    state.InPreBlock = true;
                    var preInner = RenderIsolated(node, state);
                    state.InPreBlock = false;
                    AddBox(ref current, paragraphs, state, CreateCodeBox(preInner));
                    break;

                case "UL":
                case "OL":
                    FlushAndReset(ref current, paragraphs);
                    var isOrdered = node.NodeName.Equals("OL", StringComparison.OrdinalIgnoreCase);
                    state.ListDepth++;
                    var indent = 20 * state.ListDepth;
                    var itemIndex = 0;
                    foreach (var child in node.ChildNodes)
                    {
                        if (!child.NodeName.Equals("LI", StringComparison.OrdinalIgnoreCase))
                            continue;
                        itemIndex++;
                        var liPara = new Paragraph
                        {
                            TextIndent = -16,
                            Margin = new Microsoft.UI.Xaml.Thickness(indent, 0, 0, 0)
                        };
                        var prefix = isOrdered ? $"{itemIndex}. " : "\u2022 ";
                        liPara.Inlines.Add(new Run { Text = prefix });
                        state.SuppressBlockFlush = true;
                        RenderChildren(child, ref liPara, paragraphs, state);
                        state.SuppressBlockFlush = false;
                        if (liPara.Inlines.Count > 0)
                            paragraphs.Add(liPara);
                    }
                    state.ListDepth--;
                    break;

                case "LI":
                    FlushAndReset(ref current, paragraphs);
                    current = new Paragraph();
                    state.SuppressBlockFlush = true;
                    RenderChildren(node, ref current, paragraphs, state);
                    state.SuppressBlockFlush = false;
                    FlushAndReset(ref current, paragraphs);
                    break;

                case "BR":
                    current.Inlines.Add(new LineBreak());
                    break;

                case "TABLE":
                    RenderTable(node, ref current, paragraphs);
                    break;

                case "HR":
                    FlushAndReset(ref current, paragraphs);
                    paragraphs.Add(new Paragraph
                    {
                        Inlines =
                        {
                            new InlineUIContainer
                            {
                                Child = new Rectangle
                                {
                                    Height = 2,
                                    Width = 9999,
                                    Fill = GetThemeBrush("DividerStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(0x60, 0x80, 0x80, 0x80)),
                                    Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6)
                                }
                            }
                        }
                    });
                    break;

                case "VIDEO":
                    FlushAndReset(ref current, paragraphs);
                    RenderVideo(node, paragraphs);
                    break;

                // --- Inline elements ---
                case "STRONG":
                case "B":
                    state.PushBold();
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "EM":
                case "I":
                    state.PushItalic();
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "U":
                    state.PushUnderline();
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "S":
                case "DEL":
                    state.PushStrikethrough();
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "CODE":
                case "TT":
                    state.PushMonospace();
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "SUP":
                case "SUB":
                    state.PushInlineAction(i => i.FontSize -= 4);
                    RenderChildren(node, ref current, paragraphs, state);
                    state.Pop();
                    break;

                case "A":
                    var anchor = node as IHtmlAnchorElement;
                    if (anchor == null) break;
                    if (TryAddDecodedEmail(anchor, ref current, state))
                        break;
                    var link = BuildHyperlink(anchor);
                    if (link != null)
                    {
                        state.PushHyperlink(link);
                        RenderChildren(node, ref current, paragraphs, state);
                        state.PopHyperlink();
                        if (link.Inlines.Count > 0)
                            current.Inlines.Add(link);
                    }
                    else
                    {
                        current.Inlines.Add(new Run { Text = anchor.Href ?? "" });
                    }
                    break;

                case "IMG":
                    RenderImage(node as IHtmlImageElement, current);
                    break;

                // --- Passthrough containers ---
                case "#document":
                case "HTML":
                case "HEAD":
                case "BODY":
                    RenderChildren(node, ref current, paragraphs, state);
                    break;

                case "SPAN":
                case "FONT":
                    if (node is IElement spanEl && TryAddDecodedEmail(spanEl, ref current, state))
                        break;
                    RenderChildren(node, ref current, paragraphs, state);
                    break;

                default:
                    if (IsBlockTag(node.NodeName))
                    {
                        if (!state.SuppressBlockFlush)
                            FlushAndReset(ref current, paragraphs);
                        RenderChildren(node, ref current, paragraphs, state);
                        if (!state.SuppressBlockFlush)
                            FlushAndReset(ref current, paragraphs);
                    }
                    else
                    {
                        RenderChildren(node, ref current, paragraphs, state);
                    }
                    break;
            }
        }

        private static List<Paragraph> RenderIsolated(INode node, RenderState state)
        {
            var paragraphs = new List<Paragraph>();
            var current = new Paragraph();
            RenderChildren(node, ref current, paragraphs, state);
            if (current.Inlines.Count > 0)
                paragraphs.Add(current);
            return paragraphs;
        }

        private static void AddBox(ref Paragraph current, List<Paragraph> paragraphs, RenderState state, Border box)
        {
            if (box == null) return;
            if (!state.SuppressBlockFlush)
                FlushAndReset(ref current, paragraphs);
            var container = new InlineUIContainer { Child = box };
            if (state.SuppressBlockFlush)
                current.Inlines.Add(container);
            else
                paragraphs.Add(new Paragraph { Inlines = { container } });
        }

        private static RichTextBlock ToRichText(List<Paragraph> paragraphs)
        {
            var block = new RichTextBlock
            {
                TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                IsTextSelectionEnabled = true
            };
            foreach (var p in paragraphs)
                block.Blocks.Add(p);
            return block;
        }

        private static Border CreateQuoteBox(List<Paragraph> inner)
        {
            if (inner.Count == 0) return null;
            return new Border
            {
                BorderThickness = new Microsoft.UI.Xaml.Thickness(3, 0, 0, 0),
                BorderBrush = GetThemeBrush("AppQuoteBorderBrush", Windows.UI.Color.FromArgb(255, 160, 160, 160)),
                Background = GetThemeBrush("AppQuoteBackgroundBrush", Windows.UI.Color.FromArgb(28, 128, 128, 128)),
                Padding = new Microsoft.UI.Xaml.Thickness(12, 8, 12, 8),
                CornerRadius = new Microsoft.UI.Xaml.CornerRadius(0, 6, 6, 0),
                Child = ToRichText(inner),
                Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6),
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch
            };
        }

        private static Border CreateCodeBox(List<Paragraph> inner)
        {
            if (inner.Count == 0) return null;
            var block = ToRichText(inner);
            block.FontFamily = new FontFamily("Consolas");
            return new Border
            {
                Background = GetThemeBrush("AppCodeBackgroundBrush", Windows.UI.Color.FromArgb(40, 128, 128, 128)),
                Padding = new Microsoft.UI.Xaml.Thickness(12, 8, 12, 8),
                CornerRadius = new Microsoft.UI.Xaml.CornerRadius(6),
                Child = block,
                Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6)
            };
        }

        private static bool TryAddDecodedEmail(IElement element, ref Paragraph current, RenderState state)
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
                var wrapped = state.WrapInline(new Run { Text = new string(chars) });
                if (wrapped != null)
                    current.Inlines.Add(wrapped);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static void FlushAndReset(ref Paragraph current, List<Paragraph> paragraphs)
        {
            if (current.Inlines.Count > 0)
                paragraphs.Add(current);
            current = new Paragraph();
        }

        private static bool IsBlockTag(string name)
        {
            switch (name.ToUpperInvariant())
            {
                case "TR":
                case "TD":
                case "TH":
                case "SECTION":
                case "ARTICLE":
                case "HEADER":
                case "FOOTER":
                case "NAV":
                case "ASIDE":
                case "FORM":
                case "FIELDSET":
                    return true;
                default:
                    return false;
            }
        }

        private static Hyperlink BuildHyperlink(IHtmlAnchorElement anchor)
        {
            if (anchor == null) return null;

            var href = anchor.Href ?? "";
            if (href.StartsWith("about://"))
                href = BaseUrl + href.Replace("about://", "");
            else if (href.StartsWith("about:"))
                href = "https:" + href.Replace("about:", "");

            var hyperlink = new Hyperlink
            {
                UnderlineStyle = UnderlineStyle.None,
                Foreground = GetThemeBrush("AppHyperlinkBrush", Colors.RoyalBlue)
            };

            try
            {
                var hrefUri = new Uri(href);

                if (hrefUri.Host is "www.v2ex.com" or "v2ex.com")
                {
                    var segments = hrefUri.Segments;
                    if (segments.Length >= 3)
                    {
                        hyperlink.Click += (_, _) =>
                        {
                            if (segments[1] == "member/")
                                PageStack.Next("Right", "Right", typeof(MemberView), segments[2]);
                            else if (segments[1] == "t/")
                                PageStack.Next("Right", "Right", typeof(RepliesAndTopicView),
                                    Convert.ToInt32(segments[2]));
                        };
                    }
                }
                else
                {
                    hyperlink.NavigateUri = hrefUri;
                }
            }
            catch
            {
                return null;
            }

            return hyperlink;
        }

        private static void RenderTable(INode table, ref Paragraph current, List<Paragraph> paragraphs)
        {
            FlushAndReset(ref current, paragraphs);

            var rows = new List<INode>();
            CollectTableRows(table, rows);
            if (rows.Count == 0) return;

            var maxCols = 0;
            foreach (var row in rows)
            {
                var count = 0;
                foreach (var child in row.ChildNodes)
                {
                    var name = child.NodeName.ToUpperInvariant();
                    if (name == "TD" || name == "TH") count++;
                }
                if (count > maxCols) maxCols = count;
            }
            if (maxCols == 0) return;

            var grid = new Grid
            {
                Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6),
                BorderBrush = GetThemeBrush("DividerStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(0x60, 0x80, 0x80, 0x80)),
                BorderThickness = new Microsoft.UI.Xaml.Thickness(1),
                HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch
            };

            for (var r = 0; r < rows.Count; r++)
                grid.RowDefinitions.Add(new RowDefinition { Height = Microsoft.UI.Xaml.GridLength.Auto });
            for (var c = 0; c < maxCols; c++)
                grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new Microsoft.UI.Xaml.GridLength(1, Microsoft.UI.Xaml.GridUnitType.Star) });

            var rowIndex = 0;
            foreach (var row in rows)
            {
                var cells = new List<INode>();
                foreach (var child in row.ChildNodes)
                {
                    var name = child.NodeName.ToUpperInvariant();
                    if (name == "TD" || name == "TH")
                        cells.Add(child);
                }

                var colIndex = 0;
                foreach (var cell in cells)
                {
                    var cellBlock = new RichTextBlock
                    {
                        TextWrapping = Microsoft.UI.Xaml.TextWrapping.Wrap,
                        Padding = new Microsoft.UI.Xaml.Thickness(6, 4, 6, 4)
                    };

                    var isHeader = cell.NodeName.Equals("TH", StringComparison.OrdinalIgnoreCase);

                    var cellPara = new Paragraph();
                    var cellState = new RenderState { SuppressBlockFlush = true };
                    if (isHeader) cellState.PushBold();
                    RenderChildren(cell, ref cellPara, new List<Paragraph>(), cellState);
                    if (isHeader) cellState.Pop();

                    if (cellPara.Inlines.Count > 0)
                        cellBlock.Blocks.Add(cellPara);

                    var border = new Border
                    {
                        Child = cellBlock,
                        BorderBrush = GetThemeBrush("DividerStrokeColorDefaultBrush", Windows.UI.Color.FromArgb(0x60, 0x80, 0x80, 0x80)),
                        BorderThickness = new Microsoft.UI.Xaml.Thickness(0, 0, 1, 1)
                    };

                    if (isHeader)
                    {
                        border.Background = GetThemeBrush("AppCodeBackgroundBrush", Windows.UI.Color.FromArgb(40, 128, 128, 128));
                    }

                    Grid.SetRow(border, rowIndex);
                    Grid.SetColumn(border, colIndex);
                    grid.Children.Add(border);

                    colIndex++;
                }

                rowIndex++;
            }

            paragraphs.Add(new Paragraph
            {
                Inlines = { new InlineUIContainer { Child = grid } }
            });
        }

        private static void CollectTableRows(INode node, List<INode> rows)
        {
            foreach (var child in node.ChildNodes)
            {
                if (child.NodeName.Equals("TR", StringComparison.OrdinalIgnoreCase))
                    rows.Add(child);
                else if (child.NodeName.Equals("THEAD", StringComparison.OrdinalIgnoreCase) ||
                         child.NodeName.Equals("TBODY", StringComparison.OrdinalIgnoreCase) ||
                         child.NodeName.Equals("TFOOT", StringComparison.OrdinalIgnoreCase))
                    CollectTableRows(child, rows);
            }
        }

        private static void RenderImage(IHtmlImageElement img, Paragraph current)
        {
            if (img == null)
                return;

            var source = img.Source ?? "";
            if (source.StartsWith("about:///"))
                source = BaseUrl + source.Replace("about://", "");
            else if (source.StartsWith("about:"))
                source = "https:" + source.Replace("about:", "");
            else if (source.StartsWith("//"))
                source = "https:" + source;

            if (!Uri.IsWellFormedUriString(source, UriKind.Absolute))
                return;

            var bitmap = new Image { Stretch = Stretch.None };
            var viewBox = new Viewbox
            {
                Child = bitmap,
                StretchDirection = StretchDirection.DownOnly
            };
            var loadingRing = new ProgressRing { Width = 16, Height = 16 };
            var loadingPanel = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 8,
                Padding = new Microsoft.UI.Xaml.Thickness(10, 6, 10, 6),
                Background = GetThemeBrush("CardBackgroundFillColorDefaultBrush", Windows.UI.Color.FromArgb(0x18, 0x80, 0x80, 0x80)),
                CornerRadius = new Microsoft.UI.Xaml.CornerRadius(6),
                Children =
                {
                    loadingRing,
                    new TextBlock
                    {
                        Text = "图片加载中...",
                        FontSize = 12,
                        VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Center,
                        Foreground = GetThemeBrush("TextFillColorSecondaryBrush", Windows.UI.Color.FromArgb(0xFF, 0x80, 0x80, 0x80))
                    }
                }
            };
            var retryButton = new Button
            {
                Content = "图片加载失败，点击重试",
                FontSize = 12,
                Padding = new Microsoft.UI.Xaml.Thickness(10, 6, 10, 6)
            };
            var container = new Grid
            {
                Margin = new Microsoft.UI.Xaml.Thickness(0, 4, 0, 4),
                Children = { loadingPanel, retryButton, viewBox }
            };

            void InvalidateLayout()
            {
                bitmap.InvalidateMeasure();
                viewBox.InvalidateMeasure();
                container.InvalidateMeasure();
                if (VisualTreeHelper.GetParent(container) is Microsoft.UI.Xaml.UIElement parent)
                    parent.InvalidateMeasure();
            }

            void SetVisualState(bool isLoading, bool isError)
            {
                loadingRing.IsActive = isLoading;
                loadingPanel.Visibility = isLoading ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                retryButton.Visibility = isError ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                viewBox.Visibility = !isLoading && !isError ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;
                InvalidateLayout();
            }

            bitmap.Tapped += (_, s) =>
            {
                s.Handled = true;
                PageStack.Next("Right", "Right", typeof(ImageViewerPage), source);
            };
            bitmap.ImageOpened += (_, _) => InvalidateLayout();

            var loading = 0;

            async Task LoadAsync()
            {
                if (bitmap.Source != null || Interlocked.CompareExchange(ref loading, 1, 0) != 0)
                    return;

                SetVisualState(isLoading: true, isError: false);
                try
                {
                    var bytes = await ImageBytesCache.GetOrDownloadAsync(source);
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

                    if (imgSource == null)
                    {
                        SetVisualState(isLoading: false, isError: true);
                        return;
                    }

                    bitmap.Source = imgSource;
                    SetVisualState(isLoading: false, isError: false);
                }
                catch
                {
                    SetVisualState(isLoading: false, isError: true);
                }
                finally
                {
                    Interlocked.Exchange(ref loading, 0);
                }
            }

            retryButton.Click += (_, _) =>
            {
                ImageBytesCache.Remove(source);
                _ = LoadAsync();
            };

            // Do not cancel on Unloaded: RichTextBlock reflows can temporarily detach/re-attach
            // InlineUIContainer children while sibling images finish loading, which would abort
            // in-flight loads and leave them stuck on the loading placeholder.
            current.Inlines.Add(new InlineUIContainer { Child = container });
            _ = LoadAsync();
        }

        private static void RenderVideo(INode videoNode, List<Paragraph> paragraphs)
        {
            string src = null;
            if (videoNode is IElement videoEl)
                src = videoEl.GetAttribute("src");

            if (string.IsNullOrEmpty(src))
            {
                foreach (var child in videoNode.ChildNodes)
                {
                    if (child.NodeName.Equals("SOURCE", StringComparison.OrdinalIgnoreCase))
                    {
                        if (child is IElement srcEl)
                            src = srcEl.GetAttribute("src");
                        if (!string.IsNullOrEmpty(src))
                            break;
                    }
                }
            }

            if (!string.IsNullOrEmpty(src) && Uri.TryCreate(src, UriKind.Absolute, out var videoUri))
            {
                var container = new Grid
                {
                    HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
                    Height = 400,
                    Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6),
                };

                var mediaElement = new MediaPlayerElement
                {
                    Source = MediaSource.CreateFromUri(videoUri),
                    AreTransportControlsEnabled = true,
                    AutoPlay = false,
                    HorizontalAlignment = Microsoft.UI.Xaml.HorizontalAlignment.Stretch,
                    VerticalAlignment = Microsoft.UI.Xaml.VerticalAlignment.Stretch,
                    Stretch = Microsoft.UI.Xaml.Media.Stretch.Uniform,
                };
                mediaElement.TransportControls.ShowAndHideAutomatically = true;
                mediaElement.TransportControls.IsCompact = true;

                container.Children.Add(mediaElement);

                paragraphs.Add(new Paragraph
                {
                    Margin = new Microsoft.UI.Xaml.Thickness(0, 6, 0, 6),
                    Inlines = { new InlineUIContainer { Child = container }, new LineBreak() }
                });
            }
        }

        private sealed class RenderState
        {
            private readonly List<Func<Inline, Inline>> _formatters = new();
            private readonly Stack<Hyperlink> _hyperlinks = new();

            public bool SuppressBlockFlush { get; set; }
            public int ListDepth { get; set; }
            public bool InPreBlock { get; set; }
            public bool InHyperlink => _hyperlinks.Count > 0;

            public Inline WrapInline(Inline leaf)
            {
                var result = leaf;
                for (var i = _formatters.Count - 1; i >= 0; i--)
                    result = _formatters[i](result);

                if (_hyperlinks.Count > 0)
                {
                    _hyperlinks.Peek().Inlines.Add(result);
                    return null;
                }

                return result;
            }

            private void Push(Func<Inline, Inline> formatter) => _formatters.Add(formatter);
            public void Pop() => _formatters.RemoveAt(_formatters.Count - 1);

            public void PushBold() => Push(i => new Bold { Inlines = { i } });
            public void PushItalic() => Push(i => new Italic { Inlines = { i } });
            public void PushUnderline() => Push(i => new Underline { Inlines = { i } });
            public void PushStrikethrough() => Push(i => new Span
            {
                TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough,
                Inlines = { i }
            });
            public void PushMonospace() => Push(i => new Span
            {
                FontFamily = new FontFamily("Consolas"),
                Inlines = { i }
            });
            public void PushFontSize(double size) => Push(i =>
            {
                i.FontSize = size;
                return i;
            });
            public void PushInlineAction(Action<Inline> action) => Push(i =>
            {
                action(i);
                return i;
            });

            public void PushHyperlink(Hyperlink link) => _hyperlinks.Push(link);
            public void PopHyperlink()
            {
                if (_hyperlinks.Count > 0)
                    _hyperlinks.Pop();
            }
        }
    }
}
