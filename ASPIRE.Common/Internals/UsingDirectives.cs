global using ASPIRE.Common.Constants;

global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Diagnostics.HealthChecks;
global using Microsoft.AspNetCore.Http;
global using Microsoft.AspNetCore.HttpOverrides;
global using Microsoft.AspNetCore.RateLimiting;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Diagnostics.HealthChecks;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Http.Resilience;
global using Microsoft.Extensions.Logging;

global using OpenTelemetry.Metrics;
global using OpenTelemetry.Trace;
global using OpenTelemetry;

global using Polly;

global using Serilog;
global using Serilog.Exceptions;
global using Serilog.Exceptions.Core;
global using Serilog.Exceptions.Destructurers;

global using System.Linq.Expressions;
global using System.Net;
global using System.Net.NetworkInformation;
global using System.Net.Sockets;
global using System.Security.Cryptography;
global using System.Text;
global using System.Threading.RateLimiting;
