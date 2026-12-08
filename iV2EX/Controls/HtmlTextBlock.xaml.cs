using System;
using System.Collections.Generic;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace iV2EX.Controls
{
    public sealed partial class HtmlTextBlock
    {
        private int _renderVersion;
        private CancellationTokenSource _renderCts;
        private readonly List<RichTextBlock> _textBlocks = new();
        private readonly List<Action> _cleanups = new();
        private bool _needsRenderOnLoad;

        private static readonly DependencyProperty IsTextSelectionProperty =
            DependencyProperty.Register(nameof(IsTextSelection), typeof(bool), typeof(HtmlTextBlock),
                new PropertyMetadata(true,
                    (d, e) =>
                    {
                        if (d is HtmlTextBlock element)
                        {
                            var enabled = (bool)e.NewValue;
                            foreach (var rtb in element._textBlocks)
                                rtb.IsTextSelectionEnabled = enabled;
                        }
                    }));

        private static readonly DependencyProperty TextProperty =
            DependencyProperty.Register(nameof(Text), typeof(string), typeof(HtmlTextBlock),
                new PropertyMetadata("",
                    (d, e) =>
                    {
                        if (d is HtmlTextBlock element)
                            element.StartRender(e.NewValue as string ?? "");
                    }));

        public HtmlTextBlock()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
            ActualThemeChanged += OnActualThemeChanged;
        }

        public bool IsTextSelection
        {
            get => (bool)GetValue(IsTextSelectionProperty);
            set => SetValue(IsTextSelectionProperty, value);
        }

        public string Text
        {
            get => (string)GetValue(TextProperty);
            set => SetValue(TextProperty, value);
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_needsRenderOnLoad)
            {
                _needsRenderOnLoad = false;
                var currentText = Text;
                if (!string.IsNullOrEmpty(currentText))
                    StartRender(currentText);
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            CancelAndCleanup();
            if (!string.IsNullOrEmpty(Text))
                _needsRenderOnLoad = true;
        }

        private void OnActualThemeChanged(FrameworkElement sender, object args)
        {
            if (IsLoaded && !string.IsNullOrEmpty(Text))
                StartRender(Text);
        }

        private async void StartRender(string html)
        {
            var version = ++_renderVersion;
            CancelAndCleanup();
            _needsRenderOnLoad = false;

            if (string.IsNullOrEmpty(html))
            {
                ClearVisuals();
                return;
            }

            var cts = new CancellationTokenSource();
            _renderCts = cts;

            var renderTask = HtmlRenderer.RenderAsync(html, FontSize, IsTextSelection, cts.Token);

            // Synchronous fast path: swap children in one frame without clearing first
            if (renderTask.IsCompletedSuccessfully)
            {
                ApplyResult(renderTask.Result, version);
                return;
            }

            ClearVisuals();
            HtmlRenderResult result;
            try
            {
                result = await renderTask;
            }
            catch (OperationCanceledException)
            {
                return;
            }

            ApplyResult(result, version);
        }

        private void ApplyResult(HtmlRenderResult result, int version)
        {
            if (version != _renderVersion)
            {
                foreach (var cleanup in result.Cleanups)
                    cleanup();
                return;
            }

            ClearVisuals();
            foreach (var element in result.Elements)
                RootPanel.Children.Add(element);
            _textBlocks.AddRange(result.TextBlocks);
            _cleanups.AddRange(result.Cleanups);
        }

        private void ClearVisuals()
        {
            RootPanel.Children.Clear();
            _textBlocks.Clear();
        }

        private void CancelAndCleanup()
        {
            if (_renderCts != null)
            {
                try { _renderCts.Cancel(); } catch { }
                _renderCts.Dispose();
                _renderCts = null;
            }

            if (_cleanups.Count > 0)
            {
                foreach (var cleanup in _cleanups)
                    cleanup();
                _cleanups.Clear();
            }
        }
    }
}
