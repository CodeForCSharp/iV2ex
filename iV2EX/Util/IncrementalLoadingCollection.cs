using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Foundation;
using Microsoft.UI.Xaml.Data;
using iV2EX.TupleModel;

namespace iV2EX.Util
{
    public class IncrementalLoadingCollection<T> : ObservableCollection<T>, ISupportIncrementalLoading
    {
        private bool _busy;
        private int _generation;
        public int MaxPage { get; set; }
        public int CurrentPage { get; private set; } = 1;
        public Func<int, Task<PagesBaseModel<T>>> LoadDataTask { get; set; }
        public bool HasMoreItems { get; private set; } = true;
        public bool IsBusy => _busy;

        public event Action<bool> LoadingStateChanged;
        public event Action<Exception> LoadFailed;

        public IAsyncOperation<LoadMoreItemsResult> LoadMoreItemsAsync(uint count)
        {
            if (_busy)
                return AsyncInfo.Run(_ => Task.FromResult(new LoadMoreItemsResult { Count = 0 }));
            _busy = true;
            LoadingStateChanged?.Invoke(true);
            return AsyncInfo.Run(c => LoadMoreItemsAsync(c, count));
        }

        public async Task<LoadMoreItemsResult> LoadMoreItemsAsync(CancellationToken c, uint count)
        {
            var generation = _generation;
            try
            {
                var model = await LoadDataTask(Count);
                if (generation != _generation)
                    return new LoadMoreItemsResult { Count = 0 };

                var items = model.Entity?.ToList() ?? new System.Collections.Generic.List<T>();
                MaxPage = model.Pages;
                foreach (var item in items) Add(item);
                CurrentPage++;
                HasMoreItems = CurrentPage <= MaxPage;
                return new LoadMoreItemsResult {Count = (uint) items.Count};
            }
            catch (Exception ex)
            {
                if (generation != _generation)
                    return new LoadMoreItemsResult { Count = 0 };

                HasMoreItems = false;
                LoadFailed?.Invoke(ex);
                return new LoadMoreItemsResult {Count = 0};
            }
            finally
            {
                if (generation == _generation)
                {
                    _busy = false;
                    LoadingStateChanged?.Invoke(false);
                }
            }
        }

        public void Reset()
        {
            _generation++;
            _busy = false;
            CurrentPage = 1;
            MaxPage = 0;
            HasMoreItems = true;
            Clear();
            LoadingStateChanged?.Invoke(false);
        }

        public void Retry()
        {
            if (_busy) return;
            HasMoreItems = true;
            _ = LoadMoreItemsAsync(20);
        }
    }
}