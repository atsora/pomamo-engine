// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Linq;
using Lemoine.Extensions.Business.Group;
using Lemoine.Model;

namespace Lemoine.Business.Machine
{
  /// <summary>
  /// Extensions to <see cref="AuthorizedMachinesResponse"/> to check the access to the groups
  /// </summary>
  public static class AuthorizedGroups
  {
    /// <summary>
    /// Can the user see this group, including its name ?
    /// <list type="bullet">
    /// <item>at least one machine of the group must be authorized</item>
    /// <item>except for the dynamic groups whose name comes from the configuration (for example the stopped machines):
    /// they do not reveal anything and they may be empty only for the moment</item>
    /// <item>combined group: its name is made of the names of its groups, they must all be authorized too</item>
    /// <item>list of machines: its name is made of the names of its machines, they must all be authorized</item>
    /// </list>
    /// </summary>
    /// <param name="authorizedMachines">not null</param>
    /// <param name="group">not null</param>
    /// <param name="machineFilter">optional: additional filter on the machines to consider</param>
    /// <returns></returns>
    public static bool IsGroupAuthorized (this AuthorizedMachinesResponse authorizedMachines, IGroup group, Func<IMachine, bool> machineFilter = null)
    {
      if (authorizedMachines.All) {
        return true;
      }

      var groupId = group.Id.Trim ();

      if (groupId.Contains (GroupFromId.MACHINE_LIST_SEPARATOR)) {
        var machines = group.GetMachines ().ToList ();
        return machines.All (m => authorizedMachines.IsAuthorized (m))
          && machines.Any (m => machineFilter is null || machineFilter (m));
      }

      var fromProduction = false;
      if (groupId.Contains (CombinedGroup.SEPARATOR)) {
        foreach (var id in groupId.Split (CombinedGroup.SEPARATOR)) {
          if (!authorizedMachines.IsGroupAuthorized (id, machineFilter)) {
            return false;
          }
          fromProduction |= IsFromProduction (id);
        }
      }
      else {
        fromProduction = group.Dynamic && IsFromProduction (groupId);
      }

      if (group.Dynamic && !fromProduction) {
        return true;
      }

      return group.GetMachines ()
        .Any (m => authorizedMachines.IsAuthorized (m) && (machineFilter is null || machineFilter (m)));
    }

    /// <summary>
    /// Can the user see the group with the specified id, including its name ?
    /// </summary>
    /// <param name="authorizedMachines">not null</param>
    /// <param name="groupId">not null and not empty</param>
    /// <param name="machineFilter">optional: additional filter on the machines to consider</param>
    /// <returns>false if the user is restricted and the group does not exist</returns>
    public static bool IsGroupAuthorized (this AuthorizedMachinesResponse authorizedMachines, string groupId, Func<IMachine, bool> machineFilter = null)
    {
      if (authorizedMachines.All) {
        return true;
      }

      if (string.IsNullOrWhiteSpace (groupId)) {
        return false;
      }
      var group = ServiceProvider.Get (new GroupFromId (groupId));
      return !(group is null) && authorizedMachines.IsGroupAuthorized (group, machineFilter);
    }

    /// <summary>
    /// Does the group itself come from the production ?
    /// (for example a part, a job or an operation in progress)
    /// </summary>
    static bool IsFromProduction (string groupId) =>
      ServiceProvider.Get (new GroupExtensionFromId (groupId))?.Item2 == GroupIdExtensionMatch.Dynamic;
  }
}
