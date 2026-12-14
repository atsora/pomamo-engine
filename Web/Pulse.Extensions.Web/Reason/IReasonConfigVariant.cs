// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

namespace Pulse.Extensions.Web.Reason
{
  /// <summary>
  /// A variant of a reason: one of the ways the reason is offered to the operator, with its
  /// own options and its own display name
  ///
  /// Whatever the variant the operator selects, the time is recorded under the same reason
  ///
  /// The options of a variant are only set when it is created: to change them, the variant is
  /// archived and another one is added
  /// </summary>
  public interface IReasonConfigVariant
  {
    /// <summary>
    /// Identifier, unique among the variants of all the reasons
    ///
    /// It is the ClassificationId the reason selection of the variant carries ("MSTNE7")
    ///
    /// Null or empty on a variant that is not created yet
    /// </summary>
    string Id { get; }

    /// <summary>
    /// Name the operator is offered the reason under through this variant
    ///
    /// null or empty: the name of the reason applies (<see cref="IReasonConfigReason.Name"/>)
    ///
    /// The display names of the variants of a reason differ, see <see cref="ReasonConfigVariants"/>
    ///
    /// nullable
    /// </summary>
    string Display { get; }

    /// <summary>
    /// The options of the variant, never null
    ///
    /// Exactly one of them is a main one (<see cref="IReasonConfigAvailableOption.Displayable"/>)
    /// </summary>
    IEnumerable<IReasonConfigOption> Options { get; }
  }
}
