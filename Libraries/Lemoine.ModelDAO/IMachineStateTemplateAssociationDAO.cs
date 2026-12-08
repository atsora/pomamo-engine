// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using Lemoine.Model;

namespace Lemoine.ModelDAO
{
  /// <summary>
  /// DAO interface for IMachineStateTemplateAssociation.
  /// </summary>
  public interface IMachineStateTemplateAssociationDAO: IGenericByMachineDAO<IMachineStateTemplateAssociation, long>
  {
    /// <summary>
    /// Insert a new row in database with a new machine state template association
    /// </summary>
    long Insert (IMachine machine, UtcDateTimeRange range, IMachineStateTemplate machineStateTemplate, AssociationOption option);

    /// <summary>
    /// Insert a new row in database with a new machine state template association
    /// that was created automatically, with some optional dynamic times
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="range"></param>
    /// <param name="machineStateTemplate">not null</param>
    /// <param name="nextMachineStateTemplate">machine state template to apply once the dynamic end is reached. Nullable</param>
    /// <param name="dynamic">dynamic times (start/end) description: start,end</param>
    /// <param name="option"></param>
    /// <returns></returns>
    long Insert (IMachine machine, UtcDateTimeRange range, IMachineStateTemplate machineStateTemplate, IMachineStateTemplate nextMachineStateTemplate, string dynamic, AssociationOption? option);

    /// <summary>
    /// Get all MachineStateTemplateAssociation for a specific machine within a period
    /// Valid segments have:
    /// - their beginning strictly inferior to the end of the period, AND
    /// - their end strictly superior to the beginning of the period
    /// </summary>
    /// <param name="machine"></param>
    /// <param name="start"></param>
    /// <param name="end"></param>
    /// <returns></returns>
    IList<IMachineStateTemplateAssociation> FindByMachineAndPeriod(IMachine machine, DateTime start, DateTime end);

    /// <summary>
    /// Get the main machine state template associations (not the sub-modifications) of a machine
    /// that were created after the modification with the specified id and that overlap the specified range
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="id">id of the reference modification: only the associations with a greater id are returned</param>
    /// <param name="range">not empty</param>
    /// <returns></returns>
    IList<IMachineStateTemplateAssociation> FindLaterMainAssociations (IMachine machine, long id, UtcDateTimeRange range);

    /// <summary>
    /// Insert a row in database that corresponds to a sub-modification
    /// 
    /// Check first range is not null
    /// </summary>
    /// <param name="association"></param>
    /// <param name="range">not null</param>
    /// <param name="preChange"></param>
    /// <param name="parent">optional: alternative parent</param>
    /// <returns></returns>
    IMachineModification InsertSub (IMachineStateTemplateAssociation association, UtcDateTimeRange range, Action<IMachineStateTemplateAssociation> preChange, IMachineModification parent);
  }
}
