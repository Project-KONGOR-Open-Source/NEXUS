global using ASPIRE.Common;
global using ASPIRE.Common.Compatibility;
global using ASPIRE.Common.Constants;
global using ASPIRE.Common.Enumerations.Match;
global using ASPIRE.Common.Enumerations.Statistics;
global using ASPIRE.Common.Extensions.Services;

global using ASPIRE.Tests.Infrastructure.Container;
global using ASPIRE.Tests.Infrastructure.DependencyInversion;
global using ASPIRE.Tests.Infrastructure.Factory;
global using ASPIRE.Tests.Infrastructure.Hooks;
global using ASPIRE.Tests.Utilities.Concurrency;
global using ASPIRE.Tests.Utilities.Logging;

global using ASPIRE.Tests.KONGOR.MasterServer.Helpers;
global using ASPIRE.Tests.KONGOR.MasterServer.Infrastructure;
global using ASPIRE.Tests.KONGOR.MasterServer.Models;
global using ASPIRE.Tests.KONGOR.MasterServer.Services;

global using KONGOR.MasterServer.Attributes.Serialisation;
global using KONGOR.MasterServer.Configuration;
global using KONGOR.MasterServer.Configuration.Economy;
global using KONGOR.MasterServer.Configuration.Mastery;
global using KONGOR.MasterServer.Configuration.Plinko;
global using KONGOR.MasterServer.Configuration.Store;
global using KONGOR.MasterServer.Constants;
global using KONGOR.MasterServer.Controllers.Announcements;
global using KONGOR.MasterServer.Controllers.ClientRequester;
global using KONGOR.MasterServer.Controllers.MessageOfTheDay;
global using KONGOR.MasterServer.Controllers.ServerRequester;
global using KONGOR.MasterServer.Controllers.StatisticsRequester;
global using KONGOR.MasterServer.Extensions.Cache;
global using KONGOR.MasterServer.Handlers.CDN;
global using KONGOR.MasterServer.Handlers.Compatibility;
global using KONGOR.MasterServer.Handlers.SRP;
global using KONGOR.MasterServer.Helpers.MessageOfTheDay;
global using KONGOR.MasterServer.Helpers.Stats;
global using KONGOR.MasterServer.Internals;
global using KONGOR.MasterServer.Models.Announcements;
global using KONGOR.MasterServer.Models.Configuration;
global using KONGOR.MasterServer.Models.MessageOfTheDay;
global using KONGOR.MasterServer.Models.RequestResponse.Messaging;
global using KONGOR.MasterServer.Models.RequestResponse.Quest;
global using KONGOR.MasterServer.Models.RequestResponse.ServerManagement;
global using KONGOR.MasterServer.Models.RequestResponse.SRP;
global using KONGOR.MasterServer.Models.RequestResponse.Stats;
global using KONGOR.MasterServer.Models.RequestResponse.Store;
global using KONGOR.MasterServer.Models.ServerManagement;
global using KONGOR.MasterServer.Services;

global using MERRICK.DatabaseContext.Constants;
global using MERRICK.DatabaseContext.Entities.Core;
global using MERRICK.DatabaseContext.Entities.Relational;
global using MERRICK.DatabaseContext.Entities.Statistics;
global using MERRICK.DatabaseContext.Entities.Utility;
global using MERRICK.DatabaseContext.Enumerations;
global using MERRICK.DatabaseContext.Extensions;
global using MERRICK.DatabaseContext.Handlers;
global using MERRICK.DatabaseContext.Persistence;

global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.HttpOverrides;
global using Microsoft.AspNetCore.Identity;
global using Microsoft.AspNetCore.Mvc.Testing;
global using Microsoft.AspNetCore.TestHost;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Logging.Abstractions;
global using Microsoft.Extensions.Options;
global using Microsoft.Extensions.Primitives;

global using PhpSerializerNET;

global using SecureRemotePassword;

global using StackExchange.Redis;

global using System.Collections;
global using System.IdentityModel.Tokens.Jwt;
global using System.Linq.Expressions;
global using System.Net;
global using System.Net.Http.Json;
global using System.Net.NetworkInformation;
global using System.Reflection;
global using System.Security.Cryptography;
global using System.Text;
global using System.Text.Json;
global using System.Text.Json.Nodes;
global using System.Text.RegularExpressions;
global using System.Threading.RateLimiting;

global using TUnit.Assertions;
global using TUnit.Assertions.Extensions;
global using TUnit.Core;

global using WireMock.Admin.Mappings;
