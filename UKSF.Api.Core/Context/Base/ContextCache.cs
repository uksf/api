using UKSF.Api.Core.Models;

namespace UKSF.Api.Core.Context.Base;

public class ContextCache<T> where T : MongoObject
{
    private readonly Lock _writeLock = new();
    private List<T> _data = [];
    private volatile bool _dataInitialized;
    public bool DataInitialized => _dataInitialized;
    public List<T> Data => _data;

    public void SetData(IEnumerable<T> newCollection)
    {
        lock (_writeLock)
        {
            var newCache = newCollection.ToList();
            Interlocked.Exchange(ref _data, newCache);
            _dataInitialized = true;
        }
    }

    public void UpdateItem(T item, Func<IEnumerable<T>, IEnumerable<T>> reorder = null)
    {
        lock (_writeLock)
        {
            Swap(item, reorder);
        }
    }

    public void Refresh(string id, Func<string, T> read, Func<IEnumerable<T>, IEnumerable<T>> reorder = null)
    {
        lock (_writeLock)
        {
            var item = read(id);
            if (item is null)
            {
                var removed = new List<T>(_data);
                removed.RemoveAll(x => x.Id == id);
                Interlocked.Exchange(ref _data, removed);
                return;
            }

            Swap(item, reorder);
        }
    }

    public void RemoveItem(string id)
    {
        lock (_writeLock)
        {
            var newList = new List<T>(_data);
            newList.RemoveAll(x => x.Id == id);
            Interlocked.Exchange(ref _data, newList);
        }
    }

    private void Swap(T item, Func<IEnumerable<T>, IEnumerable<T>> reorder)
    {
        var newList = new List<T>(_data);
        var index = newList.FindIndex(x => x.Id == item.Id);
        if (index >= 0)
        {
            newList[index] = item;
        }
        else
        {
            newList.Add(item);
        }

        if (reorder is not null)
        {
            newList = reorder(newList).ToList();
        }

        Interlocked.Exchange(ref _data, newList);
    }
}
