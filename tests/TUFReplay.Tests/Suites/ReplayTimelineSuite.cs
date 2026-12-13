using TUFReplay.Replay.Seeking.Timeline;
using static TestFixture;

// The timeline skips records whose channels a later record in the same move writes again. These
// checks run the same moves with and without the skipping over random records and need the scene
// to come out the same after every move.
internal static class ReplayTimelineSuite
{
  private const int Properties = 8;

  internal static void RunAll()
  {
    SkippingLeavesTheSameScene();
    MovingLandsWhereResyncLands();
    SkippingWritesLessOnOneChannel();
    ResyncRestoresInstantChannelsStillToCome();
    Console.WriteLine("TUFReplay timeline skipping tests passed.");
  }

  private static void SkippingLeavesTheSameScene()
  {
    for (int seed = 1; seed <= 300; seed++)
    {
      var random = new Random(seed);
      List<Spec> specs = RandomSpecs(random);
      var skipped = new int[Properties];
      var full = new int[Properties];
      ReplayTimeline skipping = Build(specs, skipped, skip: true);
      ReplayTimeline writing = Build(specs, full, skip: false);

      int rewindSkipping = -1;
      int rewindWriting = -1;
      skipping.RewindToStart(ref rewindSkipping, long.MaxValue);
      writing.RewindToStart(ref rewindWriting, long.MaxValue);
      AssertSame(skipped, full, seed, "rewind");

      for (int step = 0; step < 60; step++)
      {
        double target = Math.Round(random.NextDouble() * 30d - 3d, random.Next(3) == 0 ? 0 : 2);
        if (random.Next(5) == 0)
        {
          skipping.ResyncTo(target);
          writing.ResyncTo(target);
        }
        else
        {
          skipping.MoveTo(target);
          writing.MoveTo(target);
        }
        AssertSame(skipped, full, seed, "step " + step + " to " + target);
      }
    }
  }

  // A drag resyncs where it starts and then only moves. Records here take their priors from what
  // play would have shown right before them, as the bake does, so both a resync and a move have one
  // right answer: what play shows at the target.
  private static void MovingLandsWhereResyncLands()
  {
    for (int seed = 1; seed <= 300; seed++)
    {
      var random = new Random(seed);
      List<Spec> specs = RandomSpecs(random);
      foreach (bool skip in new[] { true, false })
      {
        var scene = new int[Properties];
        var records = new List<TimelineRecord>(specs.Count);
        foreach (Spec spec in specs)
          records.Add(new PlayedRecord(spec, scene, specs));
        var timeline = new ReplayTimeline(records, 1d) { SkipWrittenOver = skip };
        for (int drag = 0; drag < 20; drag++)
        {
          // The scene as play left it where the handle is grabbed.
          double from = Math.Round(random.NextDouble() * 30d - 3d, random.Next(3) == 0 ? 0 : 2);
          for (int p = 0; p < Properties; p++)
            scene[p] = Played(specs, p, from, null);
          timeline.ResyncTo(from);
          AssertPlayed(specs, scene, from, seed, skip, "resync to " + from);
          string path = from.ToString();
          for (int frame = 0; frame < 4; frame++)
          {
            double to = Math.Round(random.NextDouble() * 30d - 3d, random.Next(3) == 0 ? 0 : 2);
            path += " -> " + to;
            timeline.MoveTo(to);
            AssertPlayed(specs, scene, to, seed, skip, "drag " + path);
          }
        }
      }
    }
  }

  private static void AssertPlayed(List<Spec> specs, int[] scene, double at, int seed, bool skip, string what)
  {
    for (int p = 0; p < Properties; p++)
    {
      int played = Played(specs, p, at, null);
      Assert(
        scene[p] == played,
        "Seed "
          + seed
          + (skip ? " skipping" : " writing")
          + ", "
          + what
          + ": property "
          + p
          + " is "
          + scene[p]
          + ", play shows "
          + played
          + "."
      );
    }
  }

  // What play shows for a property at a time: a record still running writes last (the newest one),
  // else the one that ended last; 0 before any. before, when given, limits it to what play had right
  // before that record started: records started earlier, or at the same time and made earlier.
  private static int Played(List<Spec> specs, int property, double at, Spec before)
  {
    Spec running = null;
    Spec ended = null;
    foreach (Spec spec in specs)
    {
      if (Array.IndexOf(spec.Channels, property) < 0 || spec == before)
        continue;
      if (before != null)
      {
        if (spec.Start > before.Start || (spec.Start == before.Start && spec.Seq > before.Seq))
          continue;
      }
      else if (spec.Start > at)
        continue;
      bool runs = spec.Start <= at && at < spec.End;
      if (runs)
      {
        if (running == null || spec.Seq > running.Seq)
          running = spec;
      }
      else if (spec.End <= at)
      {
        if (ended == null || spec.End > ended.End || (spec.End == ended.End && spec.Seq > ended.Seq))
          ended = spec;
      }
    }
    if (running != null)
      return Running(running.Seq, at);
    return ended != null ? End(ended.Seq, property) : 0;
  }

  private static int Running(int seq, double at) => 100000 + seq * 1000 + (int)Math.Round(at * 10d);

  // A FakeRecord whose prior is what play showed right before it started.
  private sealed class PlayedRecord : TimelineRecord
  {
    private static readonly Action<int[]> Writer = _ => { };
    private readonly int[] _scene;
    private readonly Spec _spec;
    private readonly int[] _priors;

    internal PlayedRecord(Spec spec, int[] scene, List<Spec> specs)
    {
      _scene = scene;
      _spec = spec;
      Seq = spec.Seq;
      Start = spec.Start;
      End = spec.End;
      _priors = new int[spec.Channels.Length];
      for (int i = 0; i < spec.Channels.Length; i++)
        _priors[i] = Played(specs, spec.Channels[i], spec.Start, spec);
    }

    internal override void ApplyAt(double songPosition, double pitch)
    {
      foreach (int property in _spec.Channels)
        _scene[property] = Running(_spec.Seq, songPosition);
    }

    internal override void ApplyEnd()
    {
      foreach (int property in _spec.Channels)
        _scene[property] = ReplayTimelineSuite.End(_spec.Seq, property);
    }

    internal override void ApplyPrior()
    {
      for (int i = 0; i < _spec.Channels.Length; i++)
        _scene[_spec.Channels[i]] = _priors[i];
    }

    internal override void ApplyPriorOf(int channel)
    {
      if (channel == Channel)
      {
        _scene[_spec.Channels[0]] = _priors[0];
        return;
      }
      for (int i = 1; i < _spec.Channels.Length; i++)
      {
        if (MoreChannels[i - 1] == channel)
          _scene[_spec.Channels[i]] = _priors[i];
      }
    }

    internal override void AssignChannels(TimelineChannels channels)
    {
      Channel = channels.ForTarget(Writer, _spec.Channels[0]);
      if (_spec.Channels.Length == 1)
        return;
      MoreChannels = new int[_spec.Channels.Length - 1];
      for (int i = 1; i < _spec.Channels.Length; i++)
        MoreChannels[i - 1] = channels.ForTarget(Writer, _spec.Channels[i]);
    }
  }

  private static void SkippingWritesLessOnOneChannel()
  {
    var specs = new List<Spec>();
    for (int i = 0; i < 100; i++)
      specs.Add(new Spec(i, i, i + 0.5d, new[] { 0 }));
    var scene = new int[Properties];
    ReplayTimeline timeline = Build(specs, scene, skip: true);
    int written = timeline.ResyncTo(79.75d);
    Assert(written == 1, "A resync over one channel should write once, wrote " + written + ".");
    Assert(scene[0] == End(79, 0), "The last record before 79.75 s should leave its end value.");
  }

  // A drag can start where ADOFAI's restart left something on that the level only changes later; the
  // resync puts such channels back to their value before their first change.
  private static void ResyncRestoresInstantChannelsStillToCome()
  {
    var scene = new int[Properties];
    Action<int[]> writer = _ => { };
    var records = new List<TimelineRecord>
    {
      Instant(scene, writer, seq: 0, at: 10d, (0, 0, 1), (1, 0, 1)),
      Instant(scene, writer, seq: 1, at: 20d, (1, 1, 2), (2, 0, 5)),
    };
    var timeline = new ReplayTimeline(records, 1d);
    scene[0] = 7;
    scene[1] = 7;
    scene[2] = 7;
    timeline.ResyncTo(15d);
    Assert(scene[0] == 1, "Property 0 changed at 10 s and should hold 1, holds " + scene[0] + ".");
    Assert(scene[1] == 1, "Property 1 changed at 10 s and should hold 1, holds " + scene[1] + ".");
    Assert(scene[2] == 0, "Property 2 first changes at 20 s and should be back at 0, holds " + scene[2] + ".");
  }

  private static InstantRecord Instant(
    int[] scene,
    Action<int[]> writer,
    int seq,
    double at,
    params (int Property, int Before, int After)[] changes
  )
  {
    var targets = new object[changes.Length];
    for (int i = 0; i < changes.Length; i++)
      targets[i] = changes[i].Property;
    var record = new InstantRecord(
      () =>
      {
        foreach (var change in changes)
          scene[change.Property] = change.Before;
      },
      () =>
      {
        foreach (var change in changes)
          scene[change.Property] = change.After;
      },
      writer,
      targets,
      i => scene[changes[i].Property] = changes[i].Before
    );
    record.Seq = seq;
    record.Start = at;
    record.End = at;
    return record;
  }

  private static List<Spec> RandomSpecs(Random random)
  {
    int count = random.Next(1, 80);
    var specs = new List<Spec>(count);
    for (int i = 0; i < count; i++)
    {
      // Whole and half seconds make many records start and end together.
      double start = random.Next(0, 50) / 2d;
      double length = random.Next(3) == 0 ? 0d : random.Next(1, 12) / 2d;
      int channelCount = random.Next(4) == 0 ? random.Next(2, 4) : 1;
      var channels = new List<int>();
      while (channels.Count < channelCount)
      {
        int property = random.Next(Properties);
        if (!channels.Contains(property))
          channels.Add(property);
      }
      specs.Add(new Spec(i, start, start + length, channels.ToArray()));
    }
    // Creation order is not song order.
    for (int i = specs.Count - 1; i > 0; i--)
    {
      int j = random.Next(i + 1);
      (specs[i], specs[j]) = (specs[j], specs[i]);
    }
    for (int i = 0; i < specs.Count; i++)
      specs[i] = specs[i] with { Seq = i };
    return specs;
  }

  private static ReplayTimeline Build(List<Spec> specs, int[] scene, bool skip)
  {
    var records = new List<TimelineRecord>(specs.Count);
    foreach (Spec spec in specs)
      records.Add(new FakeRecord(spec, scene));
    return new ReplayTimeline(records, 1d) { SkipWrittenOver = skip };
  }

  private static void AssertSame(int[] skipped, int[] full, int seed, string when)
  {
    for (int p = 0; p < Properties; p++)
    {
      if (skipped[p] != full[p])
        Assert(
          false,
          "Seed "
            + seed
            + " "
            + when
            + ": property "
            + p
            + " is "
            + skipped[p]
            + " with skipping, "
            + full[p]
            + " without."
        );
    }
  }

  private static int End(int seq, int property) => 1000 + seq * 10 + property;

  private static int Prior(int seq, int property) => -1000 - seq * 10 - property;

  private sealed record Spec(int Seq, double Start, double End, int[] Channels);

  // Writes a value made of its own number, the property and the time, so a wrong writer shows.
  private sealed class FakeRecord : TimelineRecord
  {
    private static readonly Action<int[]> Writer = _ => { };
    private readonly int[] _scene;
    private readonly int[] _properties;
    private readonly int _id;

    internal FakeRecord(Spec spec, int[] scene)
    {
      _scene = scene;
      _properties = spec.Channels;
      _id = spec.Seq;
      Seq = spec.Seq;
      Start = spec.Start;
      End = spec.End;
    }

    internal override void ApplyAt(double songPosition, double pitch)
    {
      foreach (int property in _properties)
        _scene[property] = 100000 + _id * 1000 + (int)Math.Round(songPosition * 10d);
    }

    internal override void ApplyEnd()
    {
      foreach (int property in _properties)
        _scene[property] = ReplayTimelineSuite.End(_id, property);
    }

    internal override void ApplyPrior()
    {
      foreach (int property in _properties)
        _scene[property] = Prior(_id, property);
    }

    internal override void AssignChannels(TimelineChannels channels)
    {
      Channel = channels.ForTarget(Writer, _properties[0]);
      if (_properties.Length == 1)
        return;
      MoreChannels = new int[_properties.Length - 1];
      for (int i = 1; i < _properties.Length; i++)
        MoreChannels[i - 1] = channels.ForTarget(Writer, _properties[i]);
    }
  }
}
