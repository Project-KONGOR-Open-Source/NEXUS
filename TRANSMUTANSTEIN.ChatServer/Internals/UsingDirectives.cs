global using ASPIRE.Common;
global using ASPIRE.Common.Communication;
global using ASPIRE.Common.Compatibility;
global using ASPIRE.Common.Enumerations.Match;
global using ASPIRE.Common.Enumerations.Statistics;
global using ASPIRE.Common.Extensions.Collections;
global using ASPIRE.Common.Extensions.Cryptography;
global using ASPIRE.Common.Constants;
global using ASPIRE.Common.Extensions.Logging;
global using ASPIRE.Common.Extensions.Services;

// TODO: Move These To A Shared Project And Remove Inter-Project Dependencies
global using KONGOR.MasterServer.Configuration;
global using KONGOR.MasterServer.Configuration.Matchmaking;
global using KONGOR.MasterServer.Extensions.Cache;
global using KONGOR.MasterServer.Handlers.SRP;
global using KONGOR.MasterServer.Helpers.Stats;
global using KONGOR.MasterServer.Models.ServerManagement;

global using MERRICK.DatabaseContext.Entities.Core;
global using MERRICK.DatabaseContext.Entities.Relational;
global using MERRICK.DatabaseContext.Entities.Statistics;
global using MERRICK.DatabaseContext.Enumerations;
global using MERRICK.DatabaseContext.Extensions;
global using MERRICK.DatabaseContext.Persistence;

global using Microsoft.AspNetCore.Connections;
global using Microsoft.AspNetCore.Connections.Features;
global using Microsoft.AspNetCore.Hosting.Server;
global using Microsoft.AspNetCore.Hosting.Server.Features;
global using Microsoft.AspNetCore.HttpOverrides;
global using Microsoft.AspNetCore.Server.Kestrel.Core;
global using Microsoft.Data.SqlClient;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.EntityFrameworkCore.Diagnostics;
global using Microsoft.Extensions.Diagnostics.HealthChecks;
global using Microsoft.Extensions.Options;

global using Serilog.Context;

global using StackExchange.Redis;

global using System.Buffers;
global using System.Collections.Concurrent;
global using System.Diagnostics;
global using System.Diagnostics.CodeAnalysis;
global using System.IO.Pipelines;
global using System.Net;
global using System.Net.Sockets;
global using System.Reflection;
global using System.Runtime.CompilerServices;
global using System.Text;
global using System.Text.Json;
global using System.Threading.Channels;
global using System.Threading.RateLimiting;

global using TRANSMUTANSTEIN.ChatServer.Attributes;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Channels;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Connection;
global using TRANSMUTANSTEIN.ChatServer.CommandProcessors.Matchmaking;
global using TRANSMUTANSTEIN.ChatServer.Configuration;
global using TRANSMUTANSTEIN.ChatServer.Contracts;
global using TRANSMUTANSTEIN.ChatServer.Domain.Core;
global using TRANSMUTANSTEIN.ChatServer.Domain.Communication;
global using TRANSMUTANSTEIN.ChatServer.Domain.Matchmaking;
global using TRANSMUTANSTEIN.ChatServer.Domain.Social;
global using TRANSMUTANSTEIN.ChatServer.Extensions.Collections;
global using TRANSMUTANSTEIN.ChatServer.Extensions.Protocol;
global using TRANSMUTANSTEIN.ChatServer.Internals;
global using TRANSMUTANSTEIN.ChatServer.Services;
global using TRANSMUTANSTEIN.ChatServer.Utilities;
