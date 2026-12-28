// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Extensions.Web.Attributes;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.Core.Log;

using System.Net;
using Pulse.Web.WebDataAccess.CommonResponseDTO;


namespace Pulse.Web.WebDataAccess
{
  /// <summary>
  /// Request DTO
  /// </summary>
  [Api("Request DTO for WorkOrderMachineAssociation/Save service")]
  [ApiResponse(HttpStatusCode.InternalServerError, "Oops, something broke")]
  [Route("/WorkOrderMachineAssociation/Save/", "GET", Summary = "Deprecated. Associate a work order to a machine on a period", Notes = "To use with ?MachineId=&Range=&WorkOrderId=&ResetManufacturingOrder=&RevisionId=")]
  [Route("/Data/WorkOrderMachineAssociation/Save/", "GET", Summary = "Associate a work order to a machine on a period", Notes = "To use with ?MachineId=&Range=&WorkOrderId=&ResetManufacturingOrder=&RevisionId=")]
  public class WorkOrderMachineAssociationSave : IReturn<SaveModificationResponseDTO>
  {
    /// <summary>
    /// Machine ID
    /// </summary>
    [ApiMember(Name = "MachineId", Description = "", ParameterType = "path", DataType = "int", IsRequired = true)]
    public int MachineId { get; set; }

    /// <summary>
    /// Range in UTC
    /// </summary>
    [ApiMember(Name="Range", Description="range in UTC", ParameterType="path", DataType="string", IsRequired=true)]
    public string Range { get; set; }
    
    /// <summary>
    /// Work order ID
    /// </summary>
    [ApiMember(Name="WorkOrderId", Description="", ParameterType="path", DataType="int", IsRequired=false)]
    public int? WorkOrderId { get; set; }
    
    /// <summary>
    /// Reset the manufacturing order too. It is considered as soon as the parameter is set, whatever its value is
    /// </summary>
    [ApiMember(Name="ResetManufacturingOrder", Description="", ParameterType="path", DataType="bool", IsRequired=false)]
    public bool? ResetManufacturingOrder { get; set; }
    
    /// <summary>
    /// Revision ID
    /// </summary>
    [ApiMember(Name="RevisionId", Description="-1: auto revision", ParameterType="path", DataType="int", IsRequired=false)]
    public int? RevisionId { get; set; }
  }
}
