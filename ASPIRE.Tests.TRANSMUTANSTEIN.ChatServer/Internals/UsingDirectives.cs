global using ASPIRE.Tests.Infrastructure.Container;
global using ASPIRE.Tests.Infrastructure.DependencyInversion;
global using ASPIRE.Tests.Infrastructure.Factory;
global using ASPIRE.Tests.Infrastructure.Hooks;
global using ASPIRE.Tests.Utilities.Concurrency;
global using ASPIRE.Tests.Utilities.Logging;

global using ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Infrastructure;
global using ASPIRE.Tests.TRANSMUTANSTEIN.ChatServer.Utilities.Matchmaking;

global using KONGOR.MasterServer.Configuration;
global using KONGOR.MasterServer.Configuration.Matchmaking;
global using KONGOR.MasterServer.Extensions.Cache;
global using KONGOR.MasterServer.Handlers.SRP;
global using KONGOR.MasterServer.Helpers.Stats;
global using KONGOR.MasterServer.Internals;
global using KONGOR.MasterServer.Models.ServerManagement;

global using MERRICK.DatabaseContext.Constants;
global using MERRICK.DatabaseContext.Enumerations;
global using MERRICK.DatabaseContext.Persistence;

global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Connections;
global using Microsoft.AspNetCore.Hosting;
global using Microsoft.AspNetCore.Mvc.Testing;
global using Microsoft.Data.SqlClient;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Diagnostics;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.DependencyInjection.Extensions;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Logging.Abstractions;
global using Microsoft.Extensions.Options;

global using PhpSerializerNET;

global using Serilog.Core;
global using Serilog.Events;
global using Serilog.Extensions.Logging;

global using StackExchange.Redis;

global using ASPIRE.Common;
global using ASPIRE.Common.Compatibility;
global using ASPIRE.Common.Constants;
global using ASPIRE.Common.Enumerations.Match;
global using ASPIRE.Common.Enumerations.Statistics;
global using ASPIRE.Common.Extensions.Cryptography;

global using MERRICK.DatabaseContext.Entities.Core;
global using MERRICK.DatabaseContext.Entities.Relational;
global using MERRICK.DatabaseContext.Entities.Statistics;
global using MERRICK.DatabaseContext.Entities.Utility;

global using System.Buffers;
global using System.Collections.Concurrent;
global using System.Data.Common;
global using System.Diagnostics;
global using System.IO.Pipelines;
global using System.Net;
global using System.Net.Sockets;
global using System.Reflection;
global using System.Runtime.CompilerServices;
global using System.Text;
global using System.Text.RegularExpressions;

global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Channels;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Communication;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Matchmaking;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.MatchState;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Results;
global using TRANSMUTANSTEIN.ChatServer.Configuration;
global using TRANSMUTANSTEIN.ChatServer.Domain.Communication;
global using TRANSMUTANSTEIN.ChatServer.Domain.Core;
global using TRANSMUTANSTEIN.ChatServer.Domain.Matchmaking;
global using TRANSMUTANSTEIN.ChatServer.Domain.Social;
global using TRANSMUTANSTEIN.ChatServer.Extensions.Collections;
global using TRANSMUTANSTEIN.ChatServer.Extensions.Protocol;
global using TRANSMUTANSTEIN.ChatServer.Internals;
global using TRANSMUTANSTEIN.ChatServer.Services;
global using TRANSMUTANSTEIN.ChatServer.Utilities;

global using TUnit.Assertions;
global using TUnit.Assertions.Extensions;
global using TUnit.Core;
