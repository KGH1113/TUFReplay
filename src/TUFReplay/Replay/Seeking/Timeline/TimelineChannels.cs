using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using HarmonyLib;

namespace TUFReplay.Replay.Seeking.Timeline;

// Tells which records write the same thing, so a cursor crossing many records can skip the ones a
// later record writes over. A record never says what it writes, so a channel is what can be seen
// from outside:
// - a tween: its setter and onUpdate code, the objects their closures captured, and its plugin
//   options (an axis-constrained tween writes only its axis);
// - an instant record: its apply code and the object it applies to.
// Closure fields the tween's own code writes (TweenColor's currentColor, a decoration's newPos) hold
// the tween's moving value, not where it goes, so they are left out; every other captured value
// stays in, so two records share a channel only when the same code writes to the same objects.
// A record that cannot be told apart gets a channel of its own and is never skipped.
//
// Runs once per bake on the indexing thread; it reads managed fields only.
internal sealed class TimelineChannels
{
  private const int MaxClosureDepth = 4;

  private static readonly Dictionary<Type, FieldReader[]> ClosureFields = new Dictionary<Type, FieldReader[]>();
  private static readonly Dictionary<Type, bool> ClosureTypes = new Dictionary<Type, bool>();

  // Fields by runtime handle: the reflection objects for one field may differ by how they were found.
  private static readonly Dictionary<MethodInfo, HashSet<IntPtr>> WrittenFields =
    new Dictionary<MethodInfo, HashSet<IntPtr>>();
  private static readonly object CacheLock = new object();

  private readonly Dictionary<Key, int> _ids = new Dictionary<Key, int>(KeyComparer.Instance);
  private object[] _parts = new object[16];
  private int _length;
  private int _count;

  internal int Count => _count;

  internal int Unique() => _count++;

  internal int ForTween(Delegate setter, Delegate onUpdate, object plugin, object options)
  {
    _length = 0;
    HashSet<IntPtr> written = Written(setter, onUpdate);
    if (!AddDelegate(setter, written) || !AddDelegate(onUpdate, written))
      return Unique();
    Add(plugin);
    Add(options);
    return Intern();
  }

  // An apply delegate writing to one target; a null target for a delegate that writes one state.
  internal int ForTarget(Delegate apply, object target)
  {
    _length = 0;
    if (!AddDelegate(apply, null))
      return Unique();
    Add(target);
    return Intern();
  }

  private bool AddDelegate(Delegate value, HashSet<IntPtr> skip)
  {
    if (value is null)
    {
      Add(null);
      return true;
    }
    if (value.GetInvocationList().Length != 1)
      return false;
    Add(value.Method);
    return AddTarget(value.Target, skip, 0);
  }

  private bool AddTarget(object target, HashSet<IntPtr> skip, int depth)
  {
    if (target == null || !IsClosure(target.GetType()))
    {
      Add(target);
      return true;
    }
    if (depth > MaxClosureDepth)
      return false;
    Type type = target.GetType();
    Add(type);
    FieldReader[] fields = FieldsOf(type);
    for (int i = 0; i < fields.Length; i++)
    {
      if (skip != null && skip.Contains(fields[i].Handle))
        continue;
      object value = fields[i].Read(target);
      if (value != null && IsClosure(value.GetType()))
      {
        if (!AddTarget(value, skip, depth + 1))
          return false;
      }
      else
        Add(value);
    }
    return true;
  }

  private void Add(object part)
  {
    if (_length == _parts.Length)
      Array.Resize(ref _parts, _parts.Length * 2);
    _parts[_length++] = part;
  }

  private int Intern()
  {
    var probe = new Key(_parts, _length);
    if (_ids.TryGetValue(probe, out int id))
      return id;
    var parts = new object[_length];
    Array.Copy(_parts, parts, _length);
    id = _count++;
    _ids.Add(new Key(parts, _length), id);
    return id;
  }

  private static bool IsClosure(Type type)
  {
    lock (CacheLock)
    {
      if (ClosureTypes.TryGetValue(type, out bool known))
        return known;
    }
    bool closure = type.IsClass && type.IsDefined(typeof(CompilerGeneratedAttribute), false);
    lock (CacheLock)
      ClosureTypes[type] = closure;
    return closure;
  }

  private static HashSet<IntPtr> Written(Delegate setter, Delegate onUpdate)
  {
    HashSet<IntPtr> bySetter = WrittenBy(setter?.Method);
    HashSet<IntPtr> byUpdate = WrittenBy(onUpdate?.Method);
    if (bySetter == null || bySetter.Count == 0)
      return byUpdate;
    if (byUpdate == null || byUpdate.Count == 0)
      return bySetter;
    var both = new HashSet<IntPtr>(bySetter);
    both.UnionWith(byUpdate);
    return both;
  }

  // Closure fields a method stores to, or takes the address of to change a part of a struct.
  private static HashSet<IntPtr> WrittenBy(MethodInfo method)
  {
    if (method == null)
      return null;
    lock (CacheLock)
    {
      if (WrittenFields.TryGetValue(method, out HashSet<IntPtr> cached))
        return cached;
    }
    var fields = new HashSet<IntPtr>();
    try
    {
      foreach (KeyValuePair<OpCode, object> instruction in PatchProcessor.ReadMethodBody(method))
      {
        if (
          (instruction.Key == OpCodes.Stfld || instruction.Key == OpCodes.Ldflda)
          && instruction.Value is FieldInfo field
          && IsClosure(field.DeclaringType)
        )
          fields.Add(field.FieldHandle.Value);
      }
    }
    catch (Exception)
    {
      // Unreadable code leaves every captured value in the channel, which only skips less.
      fields.Clear();
    }
    lock (CacheLock)
      WrittenFields[method] = fields;
    return fields;
  }

  private static FieldReader[] FieldsOf(Type type)
  {
    lock (CacheLock)
    {
      if (ClosureFields.TryGetValue(type, out FieldReader[] cached))
        return cached;
    }
    FieldInfo[] fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
    Array.Sort(fields, (left, right) => string.CompareOrdinal(left.Name, right.Name));
    var readers = new FieldReader[fields.Length];
    for (int i = 0; i < fields.Length; i++)
      readers[i] = new FieldReader(fields[i]);
    lock (CacheLock)
      ClosureFields[type] = readers;
    return readers;
  }

  private sealed class FieldReader
  {
    internal readonly IntPtr Handle;
    private readonly FieldInfo _field;
    private Func<object, object> _read;

    internal FieldReader(FieldInfo field)
    {
      Handle = field.FieldHandle.Value;
      _field = field;
      try
      {
        ParameterExpression target = Expression.Parameter(typeof(object), "target");
        _read = Expression
          .Lambda<Func<object, object>>(
            Expression.Convert(
              Expression.Field(Expression.Convert(target, field.DeclaringType), field),
              typeof(object)
            ),
            target
          )
          .Compile();
      }
      catch (Exception)
      {
        _read = null;
      }
    }

    // A compiled read that the runtime refuses falls back to reflection for good.
    internal object Read(object target)
    {
      Func<object, object> read = _read;
      if (read != null)
      {
        try
        {
          return read(target);
        }
        catch (Exception)
        {
          _read = null;
        }
      }
      return _field.GetValue(target);
    }
  }

  private readonly struct Key
  {
    internal readonly object[] Parts;
    internal readonly int Length;
    internal readonly int Hash;

    internal Key(object[] parts, int length)
    {
      Parts = parts;
      Length = length;
      int hash = length;
      for (int i = 0; i < length; i++)
        hash = unchecked(hash * 31 + HashOf(parts[i]));
      Hash = hash;
    }
  }

  // Unity objects by identity: their Equals and GetHashCode are not for other threads. Anything
  // else, boxed values and plugin options included, by its own equality.
  private sealed class KeyComparer : IEqualityComparer<Key>
  {
    internal static readonly KeyComparer Instance = new KeyComparer();

    public bool Equals(Key left, Key right)
    {
      if (left.Hash != right.Hash || left.Length != right.Length)
        return false;
      for (int i = 0; i < left.Length; i++)
      {
        if (!Same(left.Parts[i], right.Parts[i]))
          return false;
      }
      return true;
    }

    public int GetHashCode(Key key) => key.Hash;
  }

  private static bool Same(object left, object right)
  {
    if (ReferenceEquals(left, right))
      return true;
    if (left == null || right == null || left is UnityEngine.Object)
      return false;
    return left.Equals(right);
  }

  private static int HashOf(object part) =>
    part == null ? 0
    : part is UnityEngine.Object ? RuntimeHelpers.GetHashCode(part)
    : part.GetHashCode();
}
