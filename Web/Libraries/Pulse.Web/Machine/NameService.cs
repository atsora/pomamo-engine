// Copyright (C) 2009-2023 Lemoine Automation Technologies
// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Lemoine.Core.Cache;
using Lemoine.Core.Log;
using Lemoine.ModelDAO;
using Pulse.Web.CommonResponseDTO;
using Lemoine.Extensions.Web.Responses;
using Lemoine.Web;
using Lemoine.Business.Machine;
using Lemoine.Extensions.Web.Interfaces;
using Lemoine.WebMiddleware.HttpContext;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace Pulse.Web.Machine
{
  /// <summary>
  /// Service to return the name of a machine or a group
  /// </summary>
  public class NameService
    : GenericCachedService<NameRequestDTO>
    , IHttpContextSupport
    , IUserSpecificResponseSupport
  {
    static readonly ILog log = LogManager.GetLogger (typeof (NameService).FullName);

    /// <summary>
    /// <see cref="IHttpContextSupport"/>
    /// </summary>
    public HttpContext HttpContext { get; set; }

    /// <summary>
    /// <see cref="IUserSpecificResponseSupport"/>
    /// </summary>
    public ClaimsPrincipal SpecificUser { get; set; }

    #region Constructors
    /// <summary>
    /// 
    /// </summary>
    public NameService ()
      : base (Lemoine.Core.Cache.CacheTimeOut.Config)
    {
    }
    #endregion // Constructors

    /// <summary>
    /// Response to GET request (no cache)
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public override object GetWithoutCache (NameRequestDTO request)
    {
      Debug.Assert (null != request);

      var authorizedMachines = Lemoine.Business.ServiceProvider
        .Get (new Lemoine.Business.Machine.AuthorizedMachines (this.HttpContext?.User));
      if (authorizedMachines.UserSpecific) {
        this.SpecificUser = this.HttpContext?.User;
      }

      if (0 < request.MachineId) {
        return GetByMachine (request.MachineId, authorizedMachines);
      }
      else if (0 < request.Id) {
        return GetByMachine (request.Id, authorizedMachines);
      }
      else {
        return GetByGroup (request, authorizedMachines);
      }
    }

    object GetByGroup (NameRequestDTO request, AuthorizedMachinesResponse authorizedMachines)
    {
      var groupId = request.GroupId;
      if (string.IsNullOrEmpty (groupId)) {
        if (log.IsErrorEnabled) {
          log.Error ($"GetByGroup: empty group id {request.GroupId}");
        }
        return new ErrorDTO ("Empty group id", ErrorStatus.WrongRequestParameter);
      }
      var groupRequest = new Lemoine.Business.Machine.GroupFromId (groupId);
      var group = Lemoine.Business.ServiceProvider
        .Get (groupRequest);

      if (null == group) {
        if (log.IsErrorEnabled) {
          log.Error ($"GetByGroup: group with id {request.GroupId} is not valid");
        }
        return new ErrorDTO ("Invalid group", ErrorStatus.WrongRequestParameter);
      }
      if (!authorizedMachines.IsGroupAuthorized (group)) {
        log.Warn ($"GetByGroup: group with id {request.GroupId} is not authorized");
        // Same response as for a group that does not exist
        return new ErrorDTO ("Invalid group", ErrorStatus.WrongRequestParameter);
      }

      var response = new NameResponseDTO (group);
      return response;
    }

    object GetByMachine (int machineId, AuthorizedMachinesResponse authorizedMachines)
    {
      using (var session = ModelDAOHelper.DAOFactory.OpenSession ()) {
        var machine = ModelDAOHelper.DAOFactory.MachineDAO.FindById (machineId);
        if (null == machine) {
          if (log.IsErrorEnabled) {
            log.Error ($"GetByMachine: machine with id {machineId} does not exist");
          }
          return new ErrorDTO ("Invalid machine id", ErrorStatus.WrongRequestParameter);
        }
        if (!authorizedMachines.IsAuthorized (machine)) {
          log.Warn ($"GetByMachine: machine with id {machineId} is not authorized");
          // Same response as for a machine that does not exist
          return new ErrorDTO ("Invalid machine id", ErrorStatus.WrongRequestParameter);
        }

        var response = new NameResponseDTO (machine);
        return response;
      }
    }
  }
}
