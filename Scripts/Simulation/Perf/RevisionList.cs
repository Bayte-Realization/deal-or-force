using System;
using System.Collections.Generic;

namespace DealOrForce.Simulation;

/// <summary>
/// A list that counts its own structural changes, so an index built over it knows when it is
/// stale without walking it. Every method that adds, removes or reorders hides the
/// <see cref="List{T}"/> one and bumps <see cref="Revision"/>; the elements themselves are
/// still edited in place, which the indexes read live. Code that takes the list as a plain
/// <see cref="List{T}"/> and changes it must call <see cref="Touch"/> afterwards.
/// </summary>
public sealed class RevisionList<T> : List<T>
{
    private int _revision;
    public int Revision => _revision;
    public void Touch() => _revision++;

    public RevisionList() { }

    public new void Add(T item) { _revision++; base.Add(item); }
    public new void AddRange(IEnumerable<T> items) { _revision++; base.AddRange(items); }
    public new void Insert(int index, T item) { _revision++; base.Insert(index, item); }
    public new void InsertRange(int index, IEnumerable<T> items) { _revision++; base.InsertRange(index, items); }
    public new bool Remove(T item) { _revision++; return base.Remove(item); }
    public new void RemoveAt(int index) { _revision++; base.RemoveAt(index); }
    public new int RemoveAll(Predicate<T> match) { _revision++; return base.RemoveAll(match); }
    public new void RemoveRange(int index, int count) { _revision++; base.RemoveRange(index, count); }
    public new void Clear() { _revision++; base.Clear(); }
    public new void Sort() { _revision++; base.Sort(); }
    public new void Sort(Comparison<T> comparison) { _revision++; base.Sort(comparison); }
    public new void Sort(IComparer<T> comparer) { _revision++; base.Sort(comparer); }
    public new void Sort(int index, int count, IComparer<T> comparer) { _revision++; base.Sort(index, count, comparer); }
    public new void Reverse() { _revision++; base.Reverse(); }
    public new void Reverse(int index, int count) { _revision++; base.Reverse(index, count); }
    public new T this[int index]
    {
        get => base[index];
        set { _revision++; base[index] = value; }
    }
}
