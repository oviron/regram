//
// Copyright (c) Fela Ameghino 2015-2026
//
// Distributed under the GNU General Public License v3.0. (See accompanying
// file LICENSE or copy at https://www.gnu.org/licenses/gpl-3.0.txt)
//

using System.Collections;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;

namespace Telegram.Collections
{
    public interface IKeyedCollection : ICollection, IList, INotifyCollectionChanged
    {
        int Index { get; set; }

        int TotalIndex { get; }

        int TotalCount { get; }

        string Key { get; }

        // Set only through FlatteningCollection.PinHeader, which adds or removes the header row.
        bool IsHeaderPinned { get; set; }

        bool HasHeader { get; }
    }

    public partial class FlatteningCollection : IncrementalCollection<object>
    {
        private readonly List<IKeyedCollection> _groups = new();

        public FlatteningCollection(IIncrementalCollectionOwner owner, params IKeyedCollection[] groups)
            : base(owner)
        {
            foreach (var group in groups)
            {
                AddInternal(group);
            }
        }

        // A group's header row *is* the group, and it renders the Key it was realized with, so a Key
        // that changes has to be published as a change to that row.
        public void InvalidateKey(IKeyedCollection collection)
        {
            var index = collection.Index;
            if (collection.HasHeader && index < Count && ReferenceEquals(this[index], collection))
            {
                this[index] = collection;
            }
        }

        // A pinned group keeps its header row while it has no items, so whatever the header
        // offers stays reachable when the group comes back empty.
        public void PinHeader(IKeyedCollection collection, bool pinned)
        {
            if (collection.IsHeaderPinned == pinned)
            {
                return;
            }

            var hadHeader = collection.HasHeader;
            collection.IsHeaderPinned = pinned;

            if (hadHeader == collection.HasHeader)
            {
                return;
            }

            if (hadHeader)
            {
                RemoveAt(collection.Index);
            }
            else
            {
                Insert(collection.Index, collection);
            }

            UpdateIndexes(collection);
            Assert();
        }

        public void AddInternal(IKeyedCollection collection)
        {
            _groups.Add(collection);
            collection.CollectionChanged += OnCollectionChanged;
            collection.Index = Count;

            if (collection.HasHeader)
            {
                Add(collection);
            }

            foreach (var item in collection)
            {
                Add(item);
            }
        }

        private void OnCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            if (sender is not IKeyedCollection collection)
            {
                return;
            }

            switch (e.Action)
            {
                case NotifyCollectionChangedAction.Add:
                    Insert(collection, e.NewStartingIndex, e.NewItems);
                    break;
                case NotifyCollectionChangedAction.Remove:
                    Remove(collection, e.OldStartingIndex, e.OldItems.Count);
                    break;
                case NotifyCollectionChangedAction.Replace:
                    Replace(collection, e.OldStartingIndex, e.OldItems[0], e.NewItems[0]);
                    break;
                case NotifyCollectionChangedAction.Reset:
                    Reset(collection);
                    break;
            }

            UpdateIndexes(collection);
            CheckCount(collection, e.Action);
            Assert();
        }

        private bool _mismatched;

        // The rows out of step with the groups go unnoticed until a reset removes more of them than
        // there are, so this names the change that did it. Once: every later change reports it again.
        private void CheckCount(IKeyedCollection collection, NotifyCollectionChangedAction action)
        {
            var last = _groups[^1];
            var expected = last.Index + last.TotalCount;

            if (expected != Count && !_mismatched)
            {
                _mismatched = true;
                Logger.Error($"{action} in group {_groups.IndexOf(collection)} of {_groups.Count}, {collection.TotalCount} rows at {collection.Index}: {Count} rows instead of {expected}");
            }
        }

        [Conditional("DEBUG")]
        private void Assert()
        {
            var temp = new List<object>();

            foreach (var collection in _groups)
            {
                if (collection.HasHeader)
                {
                    temp.Add(collection);
                }

                foreach (var item in collection)
                {
                    temp.Add(item);
                }
            }

            Debug.Assert(temp.Count == Count);

            for (int i = 0; i < Count; i++)
            {
                Debug.Assert(temp[i] == this[i]);
            }
        }

        private void Insert(IKeyedCollection collection, int newStartingIndex, IList newItems)
        {
            if (newStartingIndex == 0 && newItems.Count == collection.Count && collection.Count > 0 && collection.Key != null && !collection.IsHeaderPinned)
            {
                Insert(collection.Index, collection);
            }

            foreach (var item in newItems)
            {
                Insert(collection.TotalIndex + newStartingIndex, item);
                newStartingIndex++;
            }
        }

        private void Remove(IKeyedCollection collection, int oldStartingIndex, int oldItemsCount)
        {
            for (int i = oldStartingIndex; i < oldStartingIndex + oldItemsCount; i++)
            {
                RemoveAt(collection.TotalIndex + oldStartingIndex);
            }

            if (collection.Count == 0 && oldItemsCount > 0 && collection.Key != null && !collection.IsHeaderPinned)
            {
                RemoveAt(collection.Index);
            }
        }

        private void Replace(IKeyedCollection collection, int oldStartingIndex, object oldItem, object newItem)
        {
            this[collection.TotalIndex + oldStartingIndex] = newItem;
        }

        private void Reset(IKeyedCollection collection)
        {
            var index = _groups.IndexOf(collection);
            var count = index < _groups.Count - 1
                ? _groups[index + 1].Index - collection.Index
                : Count - collection.Index;

            for (int i = collection.Index; i < collection.Index + count; i++)
            {
                RemoveAt(collection.Index);
            }

            if (collection.IsHeaderPinned && collection.HasHeader)
            {
                Insert(collection.Index, collection);
            }

            Insert(collection, 0, collection);
        }

        private void UpdateIndexes(IKeyedCollection from)
        {
            var index = _groups.IndexOf(from);
            if (index >= 0)
            {
                var displacement = from.Index + from.TotalCount;

                for (int i = index + 1; i < _groups.Count; i++)
                {
                    _groups[i].Index = displacement;
                    displacement += _groups[i].TotalCount;
                }
            }
        }
    }
}
