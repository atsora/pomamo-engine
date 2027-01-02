// Copyright (C) 2009-2023 Lemoine Automation Technologies
// Copyright (C) 2025 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using Lemoine.Core.ExceptionManagement;
using Lemoine.Core.Log;
using Lemoine.Database.Persistent;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NHibernate;
using NHibernate.Criterion;
using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace Lemoine.GDBPersistentClasses
{
  /// <summary>
  /// Implementation of <see cref="Lemoine.ModelDAO.IMachineStateTemplateAssociationDAO">IMachineStateTemplateAssociationDAO</see>
  /// </summary>
  public class MachineStateTemplateAssociationDAO
    : SaveOnlyByMachineNHibernateDAO<MachineStateTemplateAssociation, IMachineStateTemplateAssociation, long>
    , IMachineStateTemplateAssociationDAO
  {
    static readonly string PRIORITY_KEY = "MachineStateTemplateAssociation.Priority";
    static readonly int PRIORITY_DEFAULT = 1000;

    ILog log = LogManager.GetLogger<MachineStateTemplateAssociationDAO> ();

    /// <summary>
    /// Get all MachineStateTemplateAssociation for a specific machine within a period
    /// Valid segments have:
    /// - their beginning strictly inferior to the end of the period, AND
    /// - their end strictly superior to the beginning of the period
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="start"></param>
    /// <param name="end"></param>
    /// <returns></returns>
    public IList<IMachineStateTemplateAssociation> FindByMachineAndPeriod (IMachine machine, DateTime start, DateTime end)
    {
      Debug.Assert (null != machine);

      return MachineModificationDAO.ListWithOptionalStatus<IMachineStateTemplateAssociation> (machine.Id,
        () => NHibernateHelper.GetCurrentSession ()
          .CreateCriteria<MachineStateTemplateAssociation> ()
          .Add (Restrictions.Eq ("Machine.Id", machine.Id))
          .Add (Restrictions.IsNull ("ParentGlobal"))
          .Add (Restrictions.IsNull ("ParentMachine"))
          .Add (Restrictions.Lt ("Begin", (LowerBound<DateTime>)end))
          .Add (Restrictions.Or (
            Restrictions.IsNull ("End"),
            Restrictions.Gt ("End", (UpperBound<DateTime>)start))));
    }

    /// <summary>
    /// <see cref="IMachineStateTemplateAssociationDAO"/>
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="id"></param>
    /// <param name="range">not empty</param>
    /// <returns></returns>
    public IList<IMachineStateTemplateAssociation> FindLaterMainAssociations (IMachine machine, long id, UtcDateTimeRange range)
    {
      Debug.Assert (null != machine);
      Debug.Assert (!range.IsEmpty ());

      return MachineModificationDAO.ListWithOptionalStatus<IMachineStateTemplateAssociation> (machine.Id, CreateCriteria);

      ICriteria CreateCriteria ()
      {
        var criteria = NHibernateHelper.GetCurrentSession ()
          .CreateCriteria<MachineStateTemplateAssociation> ()
          .Add (Restrictions.Eq ("Machine.Id", machine.Id))
          .Add (Restrictions.Gt ("Id", id))
          .Add (Restrictions.IsNull ("ParentGlobal"))
          .Add (Restrictions.IsNull ("ParentMachine"));
        if (range.Upper.HasValue) {
          criteria = criteria
            .Add (Restrictions.Lt ("Begin", (LowerBound<DateTime>)range.Upper.Value));
        }
        if (range.Lower.HasValue) {
          criteria = criteria
            .Add (Restrictions.Or (
              Restrictions.IsNull ("End"),
              Restrictions.Gt ("End", (UpperBound<DateTime>)range.Lower.Value)));
        }
        return criteria;
      }
    }

    /// <summary>
    /// Insert a new row in database with a new manual reason
    /// </summary>
    public long Insert (IMachine machine, UtcDateTimeRange range, IMachineStateTemplate machineStateTemplate, AssociationOption option)
    {
      var association = ModelDAO.ModelDAOHelper.ModelFactory.CreateMachineStateTemplateAssociation (machine, machineStateTemplate, range);
      association.Option = option;
      association.Priority = Lemoine.Info.ConfigSet
        .LoadAndGet (PRIORITY_KEY, PRIORITY_DEFAULT);
      return InsertModification (association);
    }

    /// <summary>
    /// <see cref="IMachineStateTemplateAssociationDAO"/>
    /// </summary>
    /// <param name="machine">not null</param>
    /// <param name="range"></param>
    /// <param name="machineStateTemplate">not null</param>
    /// <param name="nextMachineStateTemplate">nullable</param>
    /// <param name="dynamic"></param>
    /// <param name="option"></param>
    /// <returns></returns>
    public long Insert (IMachine machine, UtcDateTimeRange range, IMachineStateTemplate machineStateTemplate, IMachineStateTemplate nextMachineStateTemplate, string dynamic, AssociationOption? option)
    {
      var association = ModelDAO.ModelDAOHelper.ModelFactory.CreateMachineStateTemplateAssociation (machine, machineStateTemplate, range);
      association.NextMachineStateTemplate = nextMachineStateTemplate;
      association.Dynamic = dynamic;
      association.Option = option;
      association.Priority = Lemoine.Info.ConfigSet
        .LoadAndGet (PRIORITY_KEY, PRIORITY_DEFAULT);
      return InsertModification (association);
    }

    /// <summary>
    /// Insert a row in database that corresponds to a sub-modification
    /// </summary>
    /// <param name="association"></param>
    /// <param name="range"></param>
    /// <param name="preChange"></param>
    /// <param name="parent">optional: parent</param>
    /// <returns>persistent association</returns>
    public IMachineModification InsertSub (IMachineStateTemplateAssociation association, UtcDateTimeRange range, Action<IMachineStateTemplateAssociation> preChange, IMachineModification parent)
    {
      if (log.IsDebugEnabled) {
        log.Debug ($"InsertSub: parent.Id={association.Id},Priority={association.Priority},StatusPriority={association.StatusPriority}");
      }

      IMachineStateTemplateAssociation subModification = association.Clone (range);
      subModification.Priority = association.StatusPriority;
      preChange (subModification);
      var modificationId = InsertModification (subModification);

      var persistentSubModification = ModelDAOHelper.DAOFactory.MachineModificationDAO
          .FindById (modificationId, association.Machine);
      Debug.Assert (null != persistentSubModification);
      var mainModification = ((MachineStateTemplateAssociation)association).MainModification;
      persistentSubModification.Parent = parent ?? (mainModification ?? association);

      return persistentSubModification;
    }

    long InsertModification (IMachineStateTemplateAssociation association)
    {
      Debug.Assert (null != association);
      Debug.Assert (null != association.Machine);

      if (log.IsDebugEnabled) {
        log.Debug ($"InsertModification: Create assocation with priority {association.Priority}");
      }

      MakePersistent (association);
      return association.Id;
    }

    /// <summary>
    /// Add in the request the machine id column
    /// </summary>
    /// <param name="machineId"></param>
    /// <returns></returns>
    protected internal override ICriterion GetMachineCriterion (int machineId)
    {
      return Restrictions.Conjunction ()
        .Add (MachineModificationDAO.GetMachineCriterionWithStatus (machineId))
        .Add (Restrictions.Eq ("Machine.Id", machineId));
    }

    /// <summary>
    /// Same criterion for the modifications without any status yet
    /// </summary>
    /// <param name="machineId"></param>
    /// <returns></returns>
    protected internal override ICriterion GetFallbackMachineCriterion (int machineId)
    {
      return Restrictions.Conjunction ()
        .Add (MachineModificationDAO.GetNoStatusCriterion (machineId))
        .Add (Restrictions.Eq ("Machine.Id", machineId));
    }
  }
}
