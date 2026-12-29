// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using Lemoine.Extensions.Business.DynamicTimes;
using Lemoine.Model;

namespace Lemoine.Plugin.DynamicTime.UnitTests
{
  /// <summary>
  /// Events that are returned by the test dynamic times
  /// </summary>
  class EventSource
  {
    public IList<DateTime> Events { get; } = new List<DateTime> ();

    /// <summary>
    /// The events are known until this date/time
    /// </summary>
    public DateTime KnownUntil { get; set; }

    public void Set (DateTime knownUntil, params DateTime[] events)
    {
      this.KnownUntil = knownUntil;
      this.Events.Clear ();
      foreach (var x in events) {
        this.Events.Add (x);
      }
    }
  }

  /// <summary>
  /// Base class for the test dynamic times that return the first event after the requested date/time
  /// </summary>
  abstract class EventDynamicTimeExtension : IDynamicTimeExtension
  {
    protected abstract EventSource Source { get; }

    public abstract string Name { get; }

    public IMachine Machine { get; private set; }

    public bool UniqueInstance => true;

    public bool Initialize (IMachine machine, string parameter)
    {
      this.Machine = machine;
      return true;
    }

    public bool IsApplicable () => true;

    public DynamicTimeApplicableStatus IsApplicableAt (DateTime dateTime) => DynamicTimeApplicableStatus.Always;

    public IDynamicTimeResponse Get (DateTime dateTime, UtcDateTimeRange hint, UtcDateTimeRange limit)
    {
      var events = this.Source.Events.Where (x => (dateTime < x) && (x <= this.Source.KnownUntil));
      return events.Any ()
        ? this.CreateFinal (events.Min ())
        : this.CreateWithHint (new UtcDateTimeRange (hint.Intersects (new UtcDateTimeRange (this.Source.KnownUntil))));
    }

    public virtual DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
      => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByHint (this, range1, range2);

    public TimeSpan GetCacheTimeout (IDynamicTimeResponse data) => TimeSpan.FromTicks (0);
  }

  class EventADynamicTime : EventDynamicTimeExtension
  {
    public static EventSource EventSource { get; } = new EventSource ();

    protected override EventSource Source => EventSource;

    public override string Name => "EventA";
  }

  class EventBDynamicTime : EventDynamicTimeExtension
  {
    public static EventSource EventSource { get; } = new EventSource ();

    protected override EventSource Source => EventSource;

    public override string Name => "EventB";
  }

  /// <summary>
  /// Same as <see cref="EventADynamicTime"/>, but only the known results are compared
  /// </summary>
  class EventAByResultDynamicTime : EventDynamicTimeExtension
  {
    protected override EventSource Source => EventADynamicTime.EventSource;

    public override string Name => "EventAByResult";

    public override DynamicTimeEquivalence AreEquivalent (UtcDateTimeRange range1, UtcDateTimeRange range2)
      => Lemoine.Business.DynamicTimes.DynamicTime.AreEquivalentByResult (this, range1, range2);
  }
}
