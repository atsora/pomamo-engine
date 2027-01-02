// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;

using Lemoine.Extensions.Web.Responses;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using Pulse.Web.CommonResponseDTO;
using Pulse.Web.Machine;

namespace Pulse.Web.UnitTests.Machine
{
  /// <summary>
  /// Unit tests for the rights in the services on a given group:
  /// <see cref="GroupService"/>, <see cref="NameService"/>, <see cref="GroupZoomInService"/>,
  /// <see cref="GroupZoomOutService"/> and <see cref="MachinesFromGroupsService"/>
  /// </summary>
  public class GroupRights_UnitTest
  {
    /// <summary>
    /// The name of a group is only returned when it does not reveal anything on another company
    /// </summary>
    [TestCase ("TPART1", true)]
    [TestCase ("TPART2", false)]
    [TestCase ("TPART3", true)]
    [TestCase ("TSTOPPED", true)]
    [TestCase ("TLATE", true)]
    [TestCase ("TCELL1", true)]
    [TestCase ("TCELL2", false)]
    [TestCase ("TCELL3_TPART1", true)]
    [TestCase ("TCELL3_TPART2", false)]
    [TestCase ("TCELL1_TPART2", false)]
    [TestCase ("TCELL2_TSTOPPED", false)]
    [TestCase ("TCELL3_TSTOPPED", true)]
    public void TestRestrictedGroup (string groupId, bool authorized)
    {
      Run (true, context => {
        var groupService = new GroupService { HttpContext = context };
        var nameService = new NameService { HttpContext = context };
        var group = groupService.GetWithoutCache (new GroupRequestDTO { GroupId = groupId });
        var name = nameService.GetWithoutCache (new NameRequestDTO { GroupId = groupId });
        Assert.Multiple (() => {
          Assert.That (group, authorized ? Is.TypeOf<GroupDTO> () : Is.TypeOf<ErrorDTO> ());
          Assert.That (name, authorized ? Is.TypeOf<NameResponseDTO> () : Is.TypeOf<ErrorDTO> ());
          // The response must not be taken from the cache by another user
          Assert.That (groupService.SpecificUser, Is.SameAs (context.User));
          Assert.That (nameService.SpecificUser, Is.SameAs (context.User));
        });
      });
    }

    /// <summary>
    /// The name of a list of machines contains the names of all its machines
    /// </summary>
    [Test]
    public void TestRestrictedMachineList ()
    {
      Run (true, context => {
        var own = GroupsTestData.OwnMachine.Id;
        var other = GroupsTestData.OtherMachine.Id;
        var service = new NameService { HttpContext = context };
        Assert.Multiple (() => {
          Assert.That (service.GetWithoutCache (new NameRequestDTO { GroupId = $"{own},{own}" }), Is.TypeOf<NameResponseDTO> ());
          Assert.That (service.GetWithoutCache (new NameRequestDTO { GroupId = $"{own},{other}" }), Is.TypeOf<ErrorDTO> ());
        });
      });
    }

    /// <summary>
    /// The name of a machine of another company is not returned
    /// </summary>
    [Test]
    public void TestMachineName ([Values] bool restricted)
    {
      Run (restricted, context => {
        var service = new NameService { HttpContext = context };
        Assert.Multiple (() => {
          Assert.That (service.GetWithoutCache (new NameRequestDTO { MachineId = GroupsTestData.OwnMachine.Id }), Is.TypeOf<NameResponseDTO> ());
          var expected = restricted ? typeof (ErrorDTO) : typeof (NameResponseDTO);
          Assert.That (service.GetWithoutCache (new NameRequestDTO { MachineId = GroupsTestData.OtherMachine.Id }), Is.TypeOf (expected));
          Assert.That (service.GetWithoutCache (new NameRequestDTO { Id = GroupsTestData.OtherMachine.Id }), Is.TypeOf (expected));
        });
      });
    }

    /// <summary>
    /// The children of a group are filtered, with or without their details
    /// </summary>
    [Test]
    public void TestZoomIn ([Values] bool restricted)
    {
      Run (restricted, context => {
        var service = new GroupZoomInService { HttpContext = context };
        var response = service.GetWithoutCache (new GroupZoomInRequestDTO { GroupId = "TCELL1", Details = true }) as GroupZoomInResponseDTO;
        Assert.That (response, Is.Not.Null);
        var expected = restricted ? TestGroupZoomExtension.RESTRICTED_CHILDREN : TestGroupZoomExtension.CHILDREN;
        Assert.Multiple (() => {
          Assert.That (response.Dynamic, Is.False);
          Assert.That (response.Children, Is.EqualTo (expected));
          Assert.That (response.ChildrenDetails.Select (g => g.Id), Is.EqualTo (expected));
          Assert.That (service.SpecificUser, Is.SameAs (context.User));
        });
      });
    }

    /// <summary>
    /// A group of another company does not have any child, like a group without any zoom
    /// </summary>
    [Test]
    public void TestZoomInNotAuthorized ([Values ("TCELL2", "TPART2", "TUNKNOWN")] string groupId)
    {
      Run (true, context => {
        var service = new GroupZoomInService { HttpContext = context };
        var response = service.GetWithoutCache (new GroupZoomInRequestDTO { GroupId = groupId, Details = true }) as GroupZoomInResponseDTO;
        Assert.That (response, Is.Not.Null);
        Assert.Multiple (() => {
          Assert.That (response.Dynamic, Is.Null);
          Assert.That (response.Children, Is.Empty);
          Assert.That (response.ChildrenDetails, Is.Empty);
        });
      });
    }

    /// <summary>
    /// The parent is only returned when both groups are authorized
    /// </summary>
    [TestCase (true, "TPART1", "TCELL1")]
    [TestCase (true, "TPART2", null)]
    [TestCase (true, "TCELL3", null)]
    [TestCase (false, "TPART1", "TCELL1")]
    [TestCase (false, "TPART2", "TCELL1")]
    [TestCase (false, "TCELL3", "TCELL2")]
    public void TestZoomOut (bool restricted, string groupId, string parent)
    {
      Run (restricted, context => {
        var service = new GroupZoomOutService { HttpContext = context };
        var response = service.GetWithoutCache (new GroupZoomOutRequestDTO { GroupId = groupId }) as GroupZoomOutResponseDTO;
        Assert.That (response, Is.Not.Null);
        Assert.That (response.Parent, Is.EqualTo (parent));
      });
    }

    /// <summary>
    /// The machine details are restricted to the same machines as the machine ids
    /// </summary>
    [Test]
    public void TestMachinesFromGroups ([Values] bool restricted)
    {
      Run (restricted, context => {
        var service = new MachinesFromGroupsService { HttpContext = context };
        var response = service.GetWithoutCache (new MachinesFromGroupsRequestDTO { GroupIds = "TCELL1", MachineDetails = true }) as MachinesFromGroupsResponseDTO;
        Assert.That (response, Is.Not.Null);
        var expected = restricted
          ? new int[] { GroupsTestData.OwnMachine.Id }
          : new int[] { GroupsTestData.OwnMachine.Id, GroupsTestData.OtherMachine.Id };
        Assert.Multiple (() => {
          Assert.That (response.MachineIds, Is.EqualTo (expected));
          Assert.That (response.MachineDetails.Select (m => m.Id), Is.EqualTo (expected));
        });
      });
    }

    /// <summary>
    /// A user without company gets the names of all the groups
    /// </summary>
    [TestCase ("TPART2")]
    [TestCase ("TCELL2")]
    [TestCase ("TCELL2_TSTOPPED")]
    public void TestUnrestrictedGroup (string groupId)
    {
      Run (false, context => {
        Assert.Multiple (() => {
          Assert.That (new GroupService { HttpContext = context }.GetWithoutCache (new GroupRequestDTO { GroupId = groupId }), Is.TypeOf<GroupDTO> ());
          Assert.That (new NameService { HttpContext = context }.GetWithoutCache (new NameRequestDTO { GroupId = groupId }), Is.TypeOf<NameResponseDTO> ());
        });
      });
    }

    static void Run (bool restricted, Action<HttpContext> test)
    {
      GroupsTestData.Run (true, restricted, user => {
        var identity = new System.Security.Claims.ClaimsIdentity (new System.Security.Claims.Claim[] {
          new System.Security.Claims.Claim (System.Security.Claims.ClaimTypes.PrimarySid, user.Id.ToString ())
        });
        test (new DefaultHttpContext { User = new System.Security.Claims.ClaimsPrincipal (identity) });
        return true;
      });
    }
  }
}
