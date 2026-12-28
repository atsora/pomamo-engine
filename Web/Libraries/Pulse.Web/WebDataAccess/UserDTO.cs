// Copyright (C) 2009-2023 Lemoine Automation Technologies
//
// SPDX-License-Identifier: Apache-2.0

using System;
using Lemoine.Core.Log;

namespace Pulse.Web.WebDataAccess
{
  /// <summary>
  /// DTO for UserDTO.
  /// </summary>
  public class UserDTO
  {
    /// <summary>
    /// Id
    /// </summary>
    public int Id { get; set; }
    
    /// <summary>
    /// User name (usually first name and last name)
    /// </summary>
    public string Name { get; set; }

    /// <summary>
    /// User code (used for example as an id in other systems)
    /// </summary>
    public string Code { get; set; }
    
    /// <summary>
    /// User login (used to log in)
    /// </summary>
    public string Login { get; set; }

  }
}
