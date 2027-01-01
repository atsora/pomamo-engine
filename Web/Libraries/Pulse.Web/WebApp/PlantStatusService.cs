// Copyright (C) 2026 Atsora Solutions
//
// SPDX-License-Identifier: Apache-2.0

using System.Threading.Tasks;
using Lemoine.Extensions.Web.Interfaces;

namespace Pulse.Web.WebApp
{
  /// <summary>
  /// Tell if the drawing of the plant page of the web app can be published by <see cref="PlantUploadService"/>
  ///
  /// The response is not cached
  /// </summary>
  public class PlantStatusService : IHandler
  {
    /// <summary>
    /// Response to GET request (no cache)
    /// </summary>
    /// <param name="request"></param>
    /// <returns></returns>
    public Task<object> Get (PlantStatusRequestDTO request)
    {
      var plantFile = PlantFile.Find ();
      return Task.FromResult<object> (new PlantStatusResponseDTO {
        Available = plantFile is not null,
        Exists = plantFile?.Exists ?? false,
      });
    }
  }
}
