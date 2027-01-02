// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

using Lemoine.Extensions.Business.Group;
using Lemoine.Extensions.Business.Group.Impl;
using Lemoine.Model;
using Lemoine.ModelDAO;
using NUnit.Framework;
using Pulse.Web.CommonResponseDTO;
using Pulse.Web.Machine;

namespace Pulse.Web.UnitTests.Machine
{
  /// <summary>
  /// Machines of the groups of the test extensions
  /// </summary>
  static class GroupsTestData
  {
    static readonly string LOGIN = "GroupsServiceUnitTest";

    /// <summary>Machine of the company of the restricted user</summary>
    public static IMachine OwnMachine { get; set; }

    /// <summary>Machine of another company</summary>
    public static IMachine OtherMachine { get; set; }

    public static IGroup CreateDynamic (string id, string name, params IMachine[] machines) =>
      DynamicGroup.Create (id, name, id, () => machines, ms => ms.Intersect (machines), null, false);

    /// <summary>
    /// Run a test for a new user with the test extensions, in a transaction that is rolled back
    /// </summary>
    public static T Run<T> (bool authenticationRequired, bool withCompany, Func<IUser, T> test)
    {
      using (IDAOSession session = ModelDAOHelper.DAOFactory.OpenSession ())
      using (IDAOTransaction transaction = session.BeginTransaction ()) {
        try {
          Lemoine.Info.ConfigSet.ForceValue ("Authentication.Required", authenticationRequired);

          var machines = ModelDAOHelper.DAOFactory.MonitoredMachineDAO.FindAll ()
            .OrderBy (m => m.Id)
            .Take (2)
            .ToList ();
          var company = ModelDAOHelper.ModelFactory.CreateCompany ();
          company.Name = LOGIN;
          ModelDAOHelper.DAOFactory.CompanyDAO.MakePersistent (company);
          machines[0].Company = company;
          ModelDAOHelper.DAOFactory.MonitoredMachineDAO.MakePersistent (machines[0]);
          var user = ModelDAOHelper.ModelFactory.CreateUser (LOGIN, LOGIN);
          user.Name = LOGIN;
          if (withCompany) {
            user.Company = company;
          }
          ModelDAOHelper.DAOFactory.UserDAO.MakePersistent (user);
          ModelDAOHelper.DAOFactory.Flush ();

          GroupsTestData.OwnMachine = machines[0];
          GroupsTestData.OtherMachine = machines[1];
          Lemoine.Extensions.ExtensionManager.Add<TestProductionGroupExtension> ();
          Lemoine.Extensions.ExtensionManager.Add<TestOmittedCategoryGroupExtension> ();
          Lemoine.Extensions.ExtensionManager.Add<TestConfiguredDynamicGroupExtension> ();
          Lemoine.Extensions.ExtensionManager.Add<TestStaticGroupExtension> ();
          Lemoine.Extensions.ExtensionManager.Add<TestGroupZoomExtension> ();
          Lemoine.Extensions.ExtensionManager.Activate (false);

          return test (user);
        }
        finally {
          // Restore the state of SetUpClass. Do not de-activate the extensions: they are active by default
          // and the next tests may rely on it
          Lemoine.Extensions.ExtensionManager.ClearAdditionalExtensions ();
          Lemoine.Plugin.ReasonDefaultManagement.ReasonDefaultManagement.Install ();
          Lemoine.Info.ConfigSet.ResetForceValues ();
          transaction.Rollback ();
        }
      }
    }
  }

  /// <summary>
  /// Groups that come from the production, like the ones of the plugins GroupPart, GroupJob and GroupOperation
  /// </summary>
  public class TestProductionGroupExtension : IGroupExtension
  {
    public bool UniqueInstance => true;
    public bool Initialize () => true;
    public string GroupCategoryName => "Parts";
    public double GroupCategorySortPriority => 1.0;
    public bool OmitGroupCategory => false;
    public bool OmitInMachineSelection => false;

    public IEnumerable<IGroup> Groups => new List<IGroup> {
      GroupsTestData.CreateDynamic ("TPART1", "Own part", GroupsTestData.OwnMachine),
      GroupsTestData.CreateDynamic ("TPART2", "Other part", GroupsTestData.OtherMachine),
      GroupsTestData.CreateDynamic ("TPART3", "Shared part", GroupsTestData.OtherMachine, GroupsTestData.OwnMachine)
    };

    public GroupIdExtensionMatch GetGroupIdExtensionMatch (string groupId) =>
      this.IsGroupIdMatchFromPrefixNumber ("TPART", groupId) ? GroupIdExtensionMatch.Dynamic : GroupIdExtensionMatch.No;

    public IGroup GetGroup (string groupId) => this.GetGroupFromGroups (groupId);
  }

  /// <summary>
  /// Single production group, whose name is used as the display of the category
  /// </summary>
  public class TestOmittedCategoryGroupExtension : IGroupExtension
  {
    public bool UniqueInstance => true;
    public bool Initialize () => true;
    public string GroupCategoryName => "Jobs";
    public double GroupCategorySortPriority => 2.0;
    public bool OmitGroupCategory => true;
    public bool OmitInMachineSelection => false;

    public IEnumerable<IGroup> Groups => new List<IGroup> {
      GroupsTestData.CreateDynamic ("TJOB1", "Other job", GroupsTestData.OtherMachine)
    };

    public GroupIdExtensionMatch GetGroupIdExtensionMatch (string groupId) =>
      this.IsGroupIdMatchFromPrefixNumber ("TJOB", groupId) ? GroupIdExtensionMatch.Dynamic : GroupIdExtensionMatch.No;

    public IGroup GetGroup (string groupId) => this.GetGroupFromGroups (groupId);
  }

  /// <summary>
  /// Dynamic groups with a name from the configuration, like the one of the plugin GroupStoppedMachines
  /// </summary>
  public class TestConfiguredDynamicGroupExtension : IGroupExtension
  {
    public bool UniqueInstance => true;
    public bool Initialize () => true;
    public string GroupCategoryName => "States";
    public double GroupCategorySortPriority => 3.0;
    public bool OmitGroupCategory => false;
    public bool OmitInMachineSelection => false;

    public IEnumerable<IGroup> Groups => new List<IGroup> {
      GroupsTestData.CreateDynamic ("TSTOPPED", "Stopped machines"),
      GroupsTestData.CreateDynamic ("TLATE", "Late machines", GroupsTestData.OtherMachine)
    };

    public GroupIdExtensionMatch GetGroupIdExtensionMatch (string groupId) =>
      this.IsGroupIdMatchFromGroups (groupId) ? GroupIdExtensionMatch.Yes : GroupIdExtensionMatch.No;

    public IGroup GetGroup (string groupId) => this.GetGroupFromGroups (groupId);
  }

  /// <summary>
  /// Static groups. The first one has a zoom
  /// </summary>
  public class TestStaticGroupExtension : IGroupExtension
  {
    public bool UniqueInstance => true;
    public bool Initialize () => true;
    public string GroupCategoryName => "Cells";
    public double GroupCategorySortPriority => 4.0;
    public bool OmitGroupCategory => false;
    public bool OmitInMachineSelection => false;

    public IEnumerable<IGroup> Groups => new List<IGroup> {
      Create ("TCELL1", "Shared cell", true, GroupsTestData.OwnMachine, GroupsTestData.OtherMachine),
      Create ("TCELL2", "Other cell", false, GroupsTestData.OtherMachine),
      Create ("TCELL3", "Own cell", false, GroupsTestData.OwnMachine)
    };

    public GroupIdExtensionMatch GetGroupIdExtensionMatch (string groupId) =>
      this.IsGroupIdMatchFromPrefixNumber ("TCELL", groupId) ? GroupIdExtensionMatch.Yes : GroupIdExtensionMatch.No;

    public IGroup GetGroup (string groupId) => this.GetGroupFromGroups (groupId);

    static IGroup Create (string id, string name, bool zoom, params IMachine[] machines) =>
      new GroupFromMachineList (id, name, "TCELL", machines, null, false, zoom);
  }

  /// <summary>
  /// Zoom in the group TCELL1, and zoom out of some groups
  /// </summary>
  public class TestGroupZoomExtension : IGroupZoomExtension
  {
    public static readonly string[] CHILDREN = new string[] { "TPART1", "TPART2", "TSTOPPED", "TCELL2", "TCELL3", "TCELL3_TPART1", "TCELL3_TPART2", "TCELL2_TSTOPPED", "TCELL3_TSTOPPED" };
    public static readonly string[] RESTRICTED_CHILDREN = new string[] { "TPART1", "TSTOPPED", "TCELL3", "TCELL3_TPART1", "TCELL3_TSTOPPED" };

    public bool UniqueInstance => true;
    public bool Initialize () => true;
    public bool Dynamic => false;

    public bool ZoomIn (string parentGroupId, out IEnumerable<string> children)
    {
      var match = parentGroupId.Equals ("TCELL1");
      children = match ? CHILDREN : new string[] { };
      return match;
    }

    public bool ZoomOut (string childGroupId, out string parentGroupId)
    {
      parentGroupId = childGroupId switch {
        "TPART1" => "TCELL1",
        "TPART2" => "TCELL1",
        "TCELL3" => "TCELL2",
        _ => null
      };
      return parentGroupId is not null;
    }
  }

  /// <summary>
  /// Unit tests for <see cref="GroupsService"/>
  /// </summary>
  public class GroupsService_UnitTest
  {
    static readonly string[] ALL_GROUPS = new string[] {
      "TPART1", "TPART2", "TPART3", "TJOB1", "TSTOPPED", "TLATE", "TCELL1", "TCELL2", "TCELL3"
    };

    static readonly string[] RESTRICTED_GROUPS = new string[] {
      "TPART1", "TPART3", "TSTOPPED", "TLATE", "TCELL1", "TCELL3"
    };

    /// <summary>
    /// A user of a company does not get the groups from the production of the other companies,
    /// but still gets the dynamic groups of the configuration, even without any authorized machine
    /// </summary>
    [Test]
    public void TestRestrictedUser ([Values] bool machineList)
    {
      var response = GetGroups (true, true, new GroupsRequestDTO { MachineList = machineList });

      Assert.Multiple (() => {
        Assert.That (GetGroupIds (response), Is.EquivalentTo (RESTRICTED_GROUPS));
        // No category any more for the job, whose name is the display of the category
        Assert.That (response.GroupCategories.Select (c => c.Display), Is.EqualTo (new string[] { "Parts", "States", "Cells" }));
      });
      if (machineList) {
        Assert.That (response.MachineList.Select (m => m.Id), Is.EqualTo (new int[] { GroupsTestData.OwnMachine.Id }));
      }
    }

    /// <summary>
    /// The sub-groups of the zoom follow the same rule, also when they are combined groups
    /// </summary>
    [Test]
    public void TestRestrictedUserZoom ([Values] bool machineList)
    {
      var response = GetGroups (true, true, new GroupsRequestDTO { Zoom = true, MachineList = machineList });

      Assert.That (GetZoomIds (response), Is.EqualTo (TestGroupZoomExtension.RESTRICTED_CHILDREN));
    }

    /// <summary>
    /// An unknown user only gets the names that come from the configuration of the dynamic groups
    /// </summary>
    [Test]
    public void TestUnknownUser ()
    {
      var response = GetGroups (true, true, new GroupsRequestDTO { Login = "GroupsServiceUnknown" });

      Assert.That (GetGroupIds (response), Is.EquivalentTo (new string[] { "TSTOPPED", "TLATE" }));
    }

    /// <summary>
    /// All the groups are returned to a user without company, and when no authentication is required
    /// </summary>
    [Test]
    public void TestUnrestricted ([Values] bool authenticationRequired, [Values] bool machineList)
    {
      // With a company, the user is only unrestricted when the authentication is not required
      var response = GetGroups (authenticationRequired, !authenticationRequired, new GroupsRequestDTO { Zoom = true, MachineList = machineList });

      Assert.Multiple (() => {
        Assert.That (GetGroupIds (response), Is.EquivalentTo (ALL_GROUPS));
        Assert.That (GetZoomIds (response), Is.EqualTo (TestGroupZoomExtension.CHILDREN));
        Assert.That (response.GroupCategories.Select (c => c.Display), Is.EqualTo (new string[] { "Parts", "Other job", "States", "Cells" }));
      });
    }

    static IEnumerable<string> GetGroupIds (GroupsResponseDTO response) =>
      response.GroupCategories.SelectMany (c => c.Groups).Select (g => g.Id);

    static IEnumerable<string> GetZoomIds (GroupsResponseDTO response) =>
      response.GroupCategories.SelectMany (c => c.Groups).Single (g => g.Id.Equals ("TCELL1")).Zoom.Select (g => g.Id);

    static GroupsResponseDTO GetGroups (bool authenticationRequired, bool withCompany, GroupsRequestDTO request) =>
      GroupsTestData.Run (authenticationRequired, withCompany, user => {
        request.Login ??= user.Login;
        var response = new GroupsService ().GetWithoutCache (request) as GroupsResponseDTO;
        Assert.That (response, Is.Not.Null);
        return response;
      });
  }
}
