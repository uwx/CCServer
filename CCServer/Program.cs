// See https://aka.ms/new-console-template for more information

using System.Buffers;
using System.Buffers.Binary;
using System.Buffers.Text;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using CCServer;
using Faster.Map.Concurrent;

Console.WriteLine("Hello, World!");

var server = new Server("127.0.0.1", 25565);
server.Level = Level.CreateFlat(256, 128, 256);
await server.OperateAsync();