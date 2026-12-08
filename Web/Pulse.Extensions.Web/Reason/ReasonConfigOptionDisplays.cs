// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

namespace Pulse.Extensions.Web.Reason
{
  /// <summary>
  /// The rules of the display names of the options of a reason
  /// (<see cref="IReasonConfigOption.Display"/>):
  /// <item>a reason that carries no displayable option is offered under its name;</item>
  /// <item>each displayable option it carries is offered under its display name, else under
  /// the name of the reason;</item>
  /// <item>only a displayable option carries a display name;</item>
  /// <item>the display names of the displayable options of a reason differ, so that the
  /// operator tells them apart: at most one of them falls back to the name of the reason.</item>
  /// </summary>
  public static class ReasonConfigOptionDisplays
  {
    /// <summary>
    /// The name the operator is offered a reason under through one of its options
    /// </summary>
    /// <param name="reasonName">nullable</param>
    /// <param name="option">nullable: no option</param>
    /// <returns>the display of the option when it is set, else the name of the reason</returns>
    public static string GetDisplay (string reasonName, IReasonConfigOption option)
      => string.IsNullOrEmpty (option?.Display) ? reasonName : option.Display;

    /// <summary>
    /// Is the option displayable?
    /// </summary>
    /// <param name="availableOptions">not null</param>
    /// <param name="optionName">nullable</param>
    public static bool IsDisplayable (IEnumerable<IReasonConfigAvailableOption> availableOptions, string optionName)
      => availableOptions.Any (x => x.Displayable && string.Equals (x.Name, optionName, StringComparison.Ordinal));

    /// <summary>
    /// The errors the display names of the options of a reason break the rules with
    /// </summary>
    /// <param name="availableOptions">not null, the options every extension declares</param>
    /// <param name="reasonName">nullable, the name of the reason</param>
    /// <param name="options">nullable, the options the reason carries</param>
    /// <returns>not null, empty when the display names are valid</returns>
    public static IList<string> Check (IEnumerable<IReasonConfigAvailableOption> availableOptions, string reasonName, IEnumerable<IReasonConfigOption> options)
    {
      if (availableOptions is null) {
        throw new ArgumentNullException (nameof (availableOptions));
      }
      var errors = new List<string> ();
      var optionList = options?.ToList () ?? new List<IReasonConfigOption> ();
      var available = availableOptions.ToList ();

      var notDisplayable = optionList
        .Where (x => !string.IsNullOrEmpty (x.Display) && !IsDisplayable (available, x.Name))
        .Select (x => x.Name)
        .Distinct ()
        .ToList ();
      if (notDisplayable.Any ()) {
        errors.Add ($"The option(s) {string.Join (", ", notDisplayable)} may not carry a display name");
      }

      var duplicates = optionList
        .Where (x => IsDisplayable (available, x.Name))
        .Select (x => GetDisplay (reasonName, x))
        .GroupBy (x => x?.Trim () ?? "", StringComparer.CurrentCultureIgnoreCase)
        .Where (x => 1 < x.Count ())
        .Select (x => x.Key)
        .ToList ();
      if (duplicates.Any ()) {
        errors.Add ($"Several options of the reason are displayed as {string.Join (", ", duplicates.Select (x => $"\"{x}\""))}: their display names must differ");
      }

      return errors;
    }
  }
}
