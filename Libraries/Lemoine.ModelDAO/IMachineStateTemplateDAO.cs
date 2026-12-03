// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;

using Lemoine.Model;

namespace Lemoine.ModelDAO
{
  /// <summary>
  /// DAO interface for IMachineStateTemplate.
  /// </summary>
  public interface IMachineStateTemplateDAO: IGenericUpdateDAO<IMachineStateTemplate, int>
  {
    /// <summary>
    /// List all MachineStateTemplate with Eager Mode
    /// </summary>
    /// <returns></returns>
    IList<IMachineStateTemplate> FindAllForConfig();
    
    /// <summary>
    /// Find all the machine state templates for the specified category
    /// </summary>
    /// <param name="category"></param>
    /// <returns></returns>
    IList<IMachineStateTemplate> FindByCategory (MachineStateTemplateCategory category);

    /// <summary>
    /// Find the ids of the machine state templates that are in use, that is referenced
    /// anywhere else than in their own definition: as a sub template, next template or site
    /// attendance change of another template, as the target of a flow of another template,
    /// in an observation state slot, in a machine state template association (template or
    /// next template), in a machine observation state association, in a machine status, as
    /// the default template of a machine, in an automatic machine state template change, or
    /// in a user/machine association or slot
    ///
    /// The parameters of the plugins are not considered
    ///
    /// Note: the slots have no index on the template, so all the references are read in a
    /// single pass rather than template by template
    /// </summary>
    /// <returns>not null</returns>
    System.Threading.Tasks.Task<ISet<int>> FindInUseIdsAsync ();

    /// <summary>
    /// Is the specified machine state template in use? See <see cref="FindInUseIdsAsync"/>
    /// for what is considered
    /// </summary>
    /// <param name="machineStateTemplate">not null</param>
    /// <returns></returns>
    System.Threading.Tasks.Task<bool> IsInUseAsync (IMachineStateTemplate machineStateTemplate);
  }
}
