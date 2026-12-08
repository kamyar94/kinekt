using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Kinect;

namespace KinectLive
{
    sealed class Client
    {
        public TcpClient Tcp;
        public Stream Stream;
        public readonly object WriteLock = new object();
        public volatile bool Alive = true;
    }

    struct V3
    {
        public double X, Y, Z;
        public V3(double x, double y, double z) { X = x; Y = y; Z = z; }
        public static V3 operator +(V3 a, V3 b) { return new V3(a.X + b.X, a.Y + b.Y, a.Z + b.Z); }
        public static V3 operator -(V3 a, V3 b) { return new V3(a.X - b.X, a.Y - b.Y, a.Z - b.Z); }
        public static V3 operator -(V3 a) { return new V3(-a.X, -a.Y, -a.Z); }
        public static V3 operator *(V3 a, double k) { return new V3(a.X * k, a.Y * k, a.Z * k); }
        public static double Dot(V3 a, V3 b) { return a.X * b.X + a.Y * b.Y + a.Z * b.Z; }
        public static V3 Cross(V3 a, V3 b) { return new V3(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X); }

        // Rodrigues rotation of v about the unit axis k by deg degrees
        public static V3 Rot(V3 v, V3 k, double deg)
        {
            double r = deg * Math.PI / 180, c = Math.Cos(r), s = Math.Sin(r);
            return v * c + Cross(k, v) * s + k * (Dot(k, v) * (1 - c));
        }
    }

    static class Program
    {
        const string WsGuid = "258EAFA5-E914-47DA-95CA-C5AB0DC85B11";
        const int JointCount = 25;
        static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
        static readonly Dictionary<string, string> MimeTypes = new Dictionary<string, string>
        {
            { ".html", "text/html; charset=utf-8" }, { ".js", "text/javascript; charset=utf-8" },
            { ".css", "text/css; charset=utf-8" }, { ".json", "application/json" },
            { ".svg", "image/svg+xml" }, { ".png", "image/png" }, { ".ico", "image/x-icon" },
            { ".glb", "model/gltf-binary" }
        };

        static int port = 18492;
        static bool lan;
        static string webRoot;
        static readonly List<Client> clients = new List<Client>();
        static readonly object sourceGate = new object();
        static string mode = "off";
        static Thread sourceThread;
        static volatile bool sourceRun;
        static volatile bool sensorAvailable;
        static double fps;
        static int lastBodies;
        static string note = "";
        static ulong followed;
        static readonly UdpClient poseLink = new UdpClient();
        static readonly IPEndPoint poseService = new IPEndPoint(IPAddress.Loopback, 9302);
        const double SpotX = 0.0, SpotZ = 2.7;

        static int Main(string[] args)
        {
            string startMode = null;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--port" && i + 1 < args.Length) port = int.Parse(args[++i], Inv);
                else if (args[i] == "--lan") lan = true;
                else if (args[i] == "--root" && i + 1 < args.Length) webRoot = Path.GetFullPath(args[++i]);
                else if (args[i] == "--demo") startMode = "demo";
                else if (args[i] == "--kinect") startMode = "kinect";
            }
            if (webRoot == null)
            {
                string exeDir = AppDomain.CurrentDomain.BaseDirectory;
                webRoot = File.Exists(Path.Combine(exeDir, "kinect_live.html")) ? exeDir : Path.GetFullPath(Path.Combine(exeDir, ".."));
            }
            webRoot = webRoot.TrimEnd('\\') + "\\";

            var listener = new TcpListener(lan ? IPAddress.Any : IPAddress.Loopback, port);
            try { listener.Start(); }
            catch (SocketException e)
            {
                Console.WriteLine("Cannot listen on port " + port + ": " + e.Message);
                Console.WriteLine("Another copy may already be running. Close it or pass --port <number>.");
                return 1;
            }
            Console.WriteLine("Kinect Live bridge running at http://127.0.0.1:" + port + "/");
            Console.WriteLine("Serving " + webRoot);
            if (lan) Console.WriteLine("LAN mode: also reachable through this PC's network address.");
            Console.WriteLine("Close this window or press Ctrl+C to stop.");
            if (startMode != null) SetMode(startMode);

            while (true)
            {
                TcpClient tcp = listener.AcceptTcpClient();
                var t = new Thread(HandleConnection) { IsBackground = true };
                t.Start(tcp);
            }
        }

        // HTTP and WebSocket

        static void HandleConnection(object state)
        {
            var tcp = (TcpClient)state;
            try
            {
                tcp.NoDelay = true;
                tcp.SendTimeout = 2000;
                NetworkStream ns = tcp.GetStream();
                string head = ReadHeaders(ns);
                if (head != null)
                {
                    string[] lines = head.Split(new[] { "\r\n" }, StringSplitOptions.None);
                    string[] first = lines[0].Split(' ');
                    var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    for (int i = 1; i < lines.Length; i++)
                    {
                        int c = lines[i].IndexOf(':');
                        if (c > 0) headers[lines[i].Substring(0, c).Trim()] = lines[i].Substring(c + 1).Trim();
                    }
                    string upgrade;
                    if (first.Length < 2 || first[0] != "GET")
                        Respond(ns, 405, "text/plain", Encoding.ASCII.GetBytes("Method not allowed"));
                    else if (headers.TryGetValue("Upgrade", out upgrade) && upgrade.Equals("websocket", StringComparison.OrdinalIgnoreCase))
                        RunWebSocket(tcp, ns, headers);
                    else
                    {
                        string target = first[1], query = "";
                        int qi = target.IndexOf('?');
                        string p = qi >= 0 ? target.Substring(0, qi) : target;
                        if (qi >= 0) query = target.Substring(qi + 1);
                        if (p == "/color.jpg") ServeColor(ns, query);
                        else if (p == "/color.raw") ServeColorRaw(ns, query);
                        else if (p == "/color.json") ServeColorInfo(ns, query);
                        else ServeFile(ns, target);
                    }
                }
            }
            catch (Exception) { }
            try { tcp.Close(); } catch (Exception) { }
        }

        static string ReadHeaders(Stream s)
        {
            var buf = new List<byte>(1024);
            int b;
            while ((b = s.ReadByte()) >= 0)
            {
                buf.Add((byte)b);
                int n = buf.Count;
                if (n >= 4 && buf[n - 4] == 13 && buf[n - 3] == 10 && buf[n - 2] == 13 && buf[n - 1] == 10)
                    return Encoding.ASCII.GetString(buf.ToArray(), 0, n - 4);
                if (n > 16384) return null;
            }
            return null;
        }

        static byte[] ReadExact(Stream s, int count)
        {
            var data = new byte[count];
            int got = 0;
            while (got < count)
            {
                int r = s.Read(data, got, count - got);
                if (r <= 0) return null;
                got += r;
            }
            return data;
        }

        static void Respond(Stream s, int code, string type, byte[] body, string extraHeaders = "")
        {
            string reason = code == 200 ? "OK" : code == 400 ? "Bad Request" : code == 403 ? "Forbidden" : code == 404 ? "Not Found" :
                code == 503 ? "Service Unavailable" : "Method Not Allowed";
            string head = "HTTP/1.1 " + code.ToString(Inv) + " " + reason + "\r\nContent-Type: " + type +
                "\r\nContent-Length: " + body.Length.ToString(Inv) + "\r\nCache-Control: no-store\r\n" + extraHeaders + "Connection: close\r\n\r\n";
            byte[] h = Encoding.ASCII.GetBytes(head);
            s.Write(h, 0, h.Length);
            s.Write(body, 0, body.Length);
        }

        static void ServeFile(Stream s, string rawPath)
        {
            string path = rawPath;
            int q = path.IndexOf('?');
            if (q >= 0) path = path.Substring(0, q);
            path = Uri.UnescapeDataString(path);
            if (path == "/") path = "/kinect_live.html";
            string full = Path.GetFullPath(Path.Combine(webRoot, path.TrimStart('/').Replace('/', '\\')));
            string type;
            if (!full.StartsWith(webRoot, StringComparison.OrdinalIgnoreCase) ||
                !MimeTypes.TryGetValue(Path.GetExtension(full).ToLowerInvariant(), out type) || !File.Exists(full))
            {
                Respond(s, 404, "text/plain", Encoding.ASCII.GetBytes("Not found"));
                return;
            }
            Respond(s, 200, type, File.ReadAllBytes(full));
        }

        static bool IsAllowedOrigin(string origin)
        {
            if (origin == "null") return true;
            string p = ":" + port.ToString(Inv);
            if (origin == "http://127.0.0.1" + p || origin == "http://localhost" + p) return true;
            return lan && origin.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && origin.EndsWith(p, StringComparison.Ordinal);
        }

        static void RunWebSocket(TcpClient tcp, NetworkStream ns, Dictionary<string, string> headers)
        {
            string key, origin;
            if (!headers.TryGetValue("Sec-WebSocket-Key", out key))
            {
                Respond(ns, 400, "text/plain", Encoding.ASCII.GetBytes("Missing Sec-WebSocket-Key"));
                return;
            }
            if (headers.TryGetValue("Origin", out origin) && !IsAllowedOrigin(origin))
            {
                Respond(ns, 403, "text/plain", Encoding.ASCII.GetBytes("Origin not allowed"));
                return;
            }
            string accept;
            using (var sha = SHA1.Create())
                accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + WsGuid)));
            byte[] resp = Encoding.ASCII.GetBytes("HTTP/1.1 101 Switching Protocols\r\nUpgrade: websocket\r\nConnection: Upgrade\r\nSec-WebSocket-Accept: " + accept + "\r\n\r\n");
            ns.Write(resp, 0, resp.Length);
            tcp.ReceiveTimeout = 0;

            var client = new Client { Tcp = tcp, Stream = ns };
            lock (clients) clients.Add(client);
            Console.WriteLine("Page connected (" + (origin ?? "no origin") + ")");
            Send(client, StatusJson());
            try
            {
                while (client.Alive)
                {
                    int opcode;
                    byte[] payload = ReadFrame(ns, out opcode);
                    if (payload == null || opcode == 8) break;
                    if (opcode == 9) SendFrame(client, 0x8A, payload);
                    else if (opcode == 1) HandleCommand(Encoding.UTF8.GetString(payload).Trim());
                }
            }
            catch (Exception) { }
            client.Alive = false;
            bool none;
            lock (clients) { clients.Remove(client); none = clients.Count == 0; }
            Console.WriteLine("Page disconnected");
            if (none && !ColorWanted()) SetMode("off", true);
        }

        static byte[] ReadFrame(Stream s, out int opcode)
        {
            opcode = -1;
            byte[] h = ReadExact(s, 2);
            if (h == null) return null;
            opcode = h[0] & 0x0F;
            bool masked = (h[1] & 0x80) != 0;
            long len = h[1] & 0x7F;
            if (len == 126)
            {
                byte[] e = ReadExact(s, 2);
                if (e == null) return null;
                len = (e[0] << 8) | e[1];
            }
            else if (len == 127)
            {
                byte[] e = ReadExact(s, 8);
                if (e == null) return null;
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | e[i];
            }
            if (len > 65536) return null;
            byte[] mask = null;
            if (masked)
            {
                mask = ReadExact(s, 4);
                if (mask == null) return null;
            }
            byte[] data = len == 0 ? new byte[0] : ReadExact(s, (int)len);
            if (data == null) return null;
            if (masked) for (int i = 0; i < data.Length; i++) data[i] ^= mask[i & 3];
            return data;
        }

        static void SendFrame(Client c, byte b0, byte[] payload)
        {
            int n = payload.Length;
            byte[] header;
            if (n < 126) header = new byte[] { b0, (byte)n };
            else if (n < 65536) header = new byte[] { b0, 126, (byte)(n >> 8), (byte)n };
            else
            {
                header = new byte[10];
                header[0] = b0;
                header[1] = 127;
                for (int i = 0; i < 8; i++) header[9 - i] = (byte)((long)n >> (8 * i));
            }
            lock (c.WriteLock)
            {
                if (!c.Alive) return;
                try
                {
                    c.Stream.Write(header, 0, header.Length);
                    c.Stream.Write(payload, 0, n);
                }
                catch (Exception)
                {
                    c.Alive = false;
                    try { c.Tcp.Close(); } catch (Exception) { }
                }
            }
        }

        static void Send(Client c, string text) { SendFrame(c, 0x81, Encoding.UTF8.GetBytes(text)); }

        static void Broadcast(string text)
        {
            byte[] data = Encoding.UTF8.GetBytes(text);
            Client[] snapshot;
            lock (clients) snapshot = clients.ToArray();
            foreach (Client c in snapshot) SendFrame(c, 0x81, data);
        }

        static void HandleCommand(string cmd)
        {
            Match json = Regex.Match(cmd, "^\\{\\s*\"cmd\"\\s*:\\s*\"(\\w+)\"");
            if (json.Success) cmd = json.Groups[1].Value;
            if (cmd == "kinect" || cmd == "demo" || cmd == "off") SetMode(cmd);
            else if (cmd == "status") Broadcast(StatusJson());
        }

        static void SetMode(string next, bool alone = false)
        {
            lock (sourceGate)
            {
                offWhenAlone = next == "off" && alone;
                if (next != mode || (next != "off" && sourceThread == null))
                {
                    sourceRun = false;
                    if (sourceThread != null) { sourceThread.Join(3000); sourceThread = null; }
                    mode = next;
                    lastBodies = 0;
                    note = "";
                    if (next == "kinect" || next == "demo")
                    {
                        sourceRun = true;
                        sourceThread = new Thread(next == "kinect" ? new ThreadStart(RunKinect) : new ThreadStart(RunDemo)) { IsBackground = true };
                        sourceThread.Start();
                    }
                    Console.WriteLine("Mode: " + mode);
                }
            }
            Broadcast(StatusJson());
        }

        static void RunKinect()
        {
            KinectSensor sensor = null;
            BodyFrameReader reader = null;
            ColorFrameReader colorReader = null;
            try
            {
                sensor = KinectSensor.GetDefault();
                sensor.Open();
                reader = sensor.BodyFrameSource.OpenReader();
                colorReader = sensor.ColorFrameSource.OpenReader();
                colorReader.IsPaused = true;
                mapper = sensor.CoordinateMapper;
                var bodies = new Body[sensor.BodyFrameSource.BodyCount];
                var clock = Stopwatch.StartNew();
                long lastReport = 0;
                int framesSince = 0;
                note = "Starting the sensor...";
                while (sourceRun)
                {
                    using (BodyFrame frame = reader.AcquireLatestFrame())
                    {
                        if (frame != null)
                        {
                            frame.GetAndRefreshBodyData(bodies);
                            Vector4 fp = frame.FloorClipPlane;
                            var ids = new List<string>();
                            var list = new List<float[]>();
                            var trackingIds = new List<ulong>();
                            foreach (Body body in bodies)
                            {
                                if (body == null || !body.IsTracked) continue;
                                trackingIds.Add(body.TrackingId);
                                var j = new float[JointCount * 4];
                                for (int k = 0; k < JointCount; k++)
                                {
                                    Joint jt = body.Joints[(JointType)k];
                                    j[4 * k] = jt.Position.X;
                                    j[4 * k + 1] = jt.Position.Y;
                                    j[4 * k + 2] = jt.Position.Z;
                                    j[4 * k + 3] = (int)jt.TrackingState;
                                }
                                ids.Add(body.TrackingId.ToString(Inv));
                                list.Add(j);
                            }
                            int main = PickPerformer(trackingIds, list);
                            if (main >= 0)
                            {
                                followed = trackingIds[main];
                                SendToPoseService(ids[main], list[main], clock.Elapsed.TotalSeconds);
                            }
                            Broadcast(FrameJson("kinect", frame.RelativeTime.TotalMilliseconds, new[] { fp.X, fp.Y, fp.Z, fp.W }, ids, list, main));
                            framesSince++;
                        }
                    }
                    bool wantColor = ColorWanted();
                    if (colorReader.IsPaused == wantColor) colorReader.IsPaused = !wantColor;
                    if (wantColor)
                        using (ColorFrame cf = colorReader.AcquireLatestFrame())
                            if (cf != null) StoreColor(cf);
                    long now = clock.ElapsedMilliseconds;
                    if (now - lastReport >= 1000)
                    {
                        fps = framesSince * 1000.0 / (now - lastReport);
                        framesSince = 0;
                        lastReport = now;
                        sensorAvailable = sensor.IsAvailable && fps > 0;
                        if (sensorAvailable) note = "";
                        else if (now > 8000) note = "The sensor is not delivering frames. Check that Kinect Runtime 2.2 is installed (KinectService 2.2.1905), that the adapter's power light is on, and that the USB cable goes straight into a USB 3.0 port. See README.md.";
                        Broadcast(StatusJson());
                    }
                    Thread.Sleep(4);
                }
            }
            catch (Exception e)
            {
                note = "Kinect error: " + e.Message;
                Broadcast(StatusJson());
            }
            finally
            {
                if (reader != null) reader.Dispose();
                if (colorReader != null) colorReader.Dispose();
                mapper = null;
                if (sensor != null && sensor.IsOpen) sensor.Close();
                sensorAvailable = false;
                fps = 0;
            }
        }

        static void RunDemo()
        {
            var clock = Stopwatch.StartNew();
            long lastReport = 0;
            int framesSince = 0;
            float[] floor = { 0f, 1f, 0f, 0.85f };
            var ids = new List<string> { "demo" };
            sensorAvailable = true;
            note = "Demo mode: synthetic lifting motion, not sensor data.";
            double due = 0;
            while (sourceRun)
            {
                double t = clock.ElapsedMilliseconds / 1000.0;
                Broadcast(FrameJson("demo", t * 1000, floor, ids, new List<float[]> { DemoPose(t) }));
                framesSince++;
                long now = clock.ElapsedMilliseconds;
                if (now - lastReport >= 1000)
                {
                    fps = framesSince * 1000.0 / (now - lastReport);
                    framesSince = 0;
                    lastReport = now;
                    Broadcast(StatusJson());
                }
                due += 1000.0 / 30;
                if (due < now - 100) due = now;
                int wait = (int)(due - clock.ElapsedMilliseconds);
                if (wait > 0) Thread.Sleep(wait);
            }
            sensorAvailable = false;
            fps = 0;
        }

        static double Cos(double deg) { return Math.Cos(deg * Math.PI / 180); }
        static double Sin(double deg) { return Math.Sin(deg * Math.PI / 180); }

        // A person 2.3 m in front of a sensor mounted 0.85 m above the floor, repeating a 6 s lift
        static float[] DemoPose(double t)
        {
            double phase = (t % 6.0) / 6.0;
            double s = 0.5 - 0.5 * Math.Cos(2 * Math.PI * phase);
            V3 up = new V3(0, 1, 0), right = new V3(1, 0, 0), fwd = new V3(0, 0, -1), flexAxis = new V3(-1, 0, 0);
            const double floorY = -0.85, z0 = 2.3;
            var P = new V3[JointCount];
            var S = new int[JointCount];
            for (int i = 0; i < JointCount; i++) S[i] = 2;

            double knee = 75 * s, phiS = 0.4 * knee, phiT = 0.6 * knee;
            const double shank = 0.42, thigh = 0.43;
            for (int side = 0; side < 2; side++)
            {
                double sx = side == 0 ? -1 : 1;
                int hip = side == 0 ? 12 : 16;
                V3 ankle = new V3(0.11 * sx, floorY + 0.08, z0);
                V3 kneeP = ankle + up * (shank * Cos(phiS)) + fwd * (shank * Sin(phiS));
                V3 hipP = kneeP + up * (thigh * Cos(phiT)) - fwd * (thigh * Sin(phiT));
                P[hip] = hipP;
                P[hip + 1] = kneeP;
                P[hip + 2] = ankle;
                P[hip + 3] = ankle + fwd * 0.13 - up * 0.05;
            }

            double trunk = 8 + 47 * s, twist = 12 * Math.Sin(2 * Math.PI * phase) * s;
            V3 ut = V3.Rot(up, flexAxis, trunk);
            V3 rt = V3.Rot(right, ut, twist);
            V3 ft = V3.Cross(ut, rt);
            P[0] = (P[12] + P[16]) * 0.5 + up * 0.04;
            P[1] = P[0] + ut * 0.26;
            P[20] = P[1] + ut * 0.24;
            P[2] = P[20] + V3.Rot(ut, -rt, 10 + 10 * s) * 0.07;
            P[3] = P[2] + V3.Rot(ut, -rt, 15 + 20 * s) * 0.13;

            for (int side = 0; side < 2; side++)
            {
                double sx = side == 0 ? -1 : 1;
                int sh = side == 0 ? 4 : 8;
                double flex = 15 + 70 * s, abd = 12, elbow = 25 + 55 * s;
                V3 shoulder = P[20] + rt * (0.18 * sx) - ut * 0.03;
                V3 upper = V3.Rot(V3.Rot(-ut, ft, -abd * sx), rt, flex);
                V3 elbowP = shoulder + upper * 0.28;
                V3 fore = V3.Rot(upper, rt, elbow);
                V3 wrist = elbowP + fore * 0.25;
                V3 hand = wrist + fore * 0.07;
                P[sh] = shoulder;
                P[sh + 1] = elbowP;
                P[sh + 2] = wrist;
                P[sh + 3] = hand;
                P[side == 0 ? 21 : 23] = hand + fore * 0.06;
                P[side == 0 ? 22 : 24] = hand + fore * 0.02 - rt * (0.03 * sx);
            }

            if (s > 0.75) { S[14] = S[15] = S[18] = S[19] = 1; }
            if (s > 0.9) { S[7] = S[11] = S[21] = S[22] = S[23] = S[24] = 1; }

            var j = new float[JointCount * 4];
            for (int i = 0; i < JointCount; i++)
            {
                j[4 * i] = (float)P[i].X;
                j[4 * i + 1] = (float)P[i].Y;
                j[4 * i + 2] = (float)P[i].Z;
                j[4 * i + 3] = S[i];
            }
            return j;
        }

        static int PickPerformer(List<ulong> trackingIds, List<float[]> bodies)
        {
            int best = -1;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < bodies.Count; i++)
            {
                if (followed != 0 && trackingIds[i] == followed) return i;
                double dx = bodies[i][0] - SpotX, dz = bodies[i][2] - SpotZ;     // joint 0 is the spine base
                double d = Math.Sqrt(dx * dx + dz * dz);
                if (d < bestDistance) { bestDistance = d; best = i; }
            }
            return best;
        }

        static void SendToPoseService(string id, float[] j, double seconds)
        {
            var sb = new StringBuilder(1700);
            sb.Append("{\"t\":").Append(seconds.ToString("0.000", Inv)).Append(",\"id\":\"").Append(id).Append("\",\"j\":[");
            for (int i = 0; i < j.Length; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append((i & 3) == 3 ? ((int)j[i]).ToString(Inv) : F(j[i]));
            }
            sb.Append("]}");
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(sb.ToString());
                poseLink.Send(data, data.Length, poseService);
            }
            catch (Exception) { }
        }

        // The Kinect's colour camera for the camera service
        static readonly Stopwatch upTime = Stopwatch.StartNew();
        static readonly object colorGate = new object();
        static byte[] colorRaw, colorSpare;              // YUY2 frames, 2 bytes a pixel
        static int colorW = 1920, colorH = 1080;
        static long colorAt = -100000, colorSeq;
        static long colorAsked = -100000;
        static double colorFps, exposureMs, intervalMs, colorGain, encodeMs, convertMs;
        static int colorFramesSince;
        static long colorFpsAt;
        static volatile CoordinateMapper mapper;
        static double[] colorLens;                         // full frame
        static long lensTriedAt = -100000;
        static bool offWhenAlone;
        static bool yuvFull, yuvChecked;
        static string yuvNote = "";
        static readonly object jpegGate = new object();
        static byte[] jpegCache;
        static long jpegSeq = -1;
        static int jpegW, jpegQ;
        static ImageCodecInfo jpegCodec;

        static bool ColorWanted() { return upTime.ElapsedMilliseconds - Interlocked.Read(ref colorAsked) < 3000; }

        static void StoreColor(ColorFrame cf)
        {
            FrameDescription d = cf.FrameDescription;
            int size = d.Width * d.Height * 2;
            byte[] buf = colorSpare;
            if (buf == null || buf.Length != size) buf = new byte[size];
            if (cf.RawColorImageFormat == ColorImageFormat.Yuy2) cf.CopyRawFrameDataToArray(buf);
            else cf.CopyConvertedFrameDataToArray(buf, ColorImageFormat.Yuy2);
            if (!yuvChecked) CheckConversion(cf, buf, d.Width, d.Height);
            ColorCameraSettings cs = cf.ColorCameraSettings;
            long now = upTime.ElapsedMilliseconds;
            lock (colorGate)
            {
                colorSpare = colorRaw;
                colorRaw = buf;
                colorW = d.Width;
                colorH = d.Height;
                colorAt = now;
                colorSeq++;
                if (cs != null)
                {
                    exposureMs = cs.ExposureTime.TotalMilliseconds;
                    intervalMs = cs.FrameInterval.TotalMilliseconds;
                    colorGain = cs.Gain;
                }
            }
            colorFramesSince++;
            if (now - colorFpsAt >= 1000)
            {
                colorFps = colorFramesSince * 1000.0 / Math.Max(1, now - colorFpsAt);
                colorFramesSince = 0;
                colorFpsAt = now;
            }
        }

        static void CheckConversion(ColorFrame cf, byte[] yuy2, int W, int H)
        {
            yuvChecked = true;
            try
            {
                var bgra = new byte[W * H * 4];
                cf.CopyConvertedFrameDataToArray(bgra, ColorImageFormat.Bgra);
                double errVideo = 0, errFull = 0;
                int n = 0;
                var rgb = new int[3];
                for (int y = 7; y < H; y += 37)
                    for (int x = 11; x < W; x += 41)
                    {
                        int p = (y * W + x) * 2, pair = (y * W + (x & ~1)) * 2, q = (y * W + x) * 4;
                        int Y = yuy2[p], U = yuy2[pair + 1] - 128, V = yuy2[pair + 3] - 128;
                        ToRgb(Y, U, V, false, rgb);
                        errVideo += Math.Abs(rgb[0] - bgra[q + 2]) + Math.Abs(rgb[1] - bgra[q + 1]) + Math.Abs(rgb[2] - bgra[q]);
                        ToRgb(Y, U, V, true, rgb);
                        errFull += Math.Abs(rgb[0] - bgra[q + 2]) + Math.Abs(rgb[1] - bgra[q + 1]) + Math.Abs(rgb[2] - bgra[q]);
                        n += 3;
                    }
                yuvFull = errFull < errVideo;
                yuvNote = "colour conversion: " + (yuvFull ? "full" : "video") + " range, mean difference from the SDK's " +
                    (Math.Min(errFull, errVideo) / Math.Max(1, n)).ToString("0.0", Inv) + " levels (other range " +
                    (Math.Max(errFull, errVideo) / Math.Max(1, n)).ToString("0.0", Inv) + ")";
                Console.WriteLine("Colour picture: " + yuvNote);
            }
            catch (Exception e) { yuvNote = "colour conversion not checked: " + e.Message; }
        }

        static void ToRgb(int Y, int U, int V, bool full, int[] rgb)
        {
            int r, g, b;
            if (full)
            {
                r = Y + ((359 * V) >> 8);
                g = Y - ((88 * U + 183 * V) >> 8);
                b = Y + ((454 * U) >> 8);
            }
            else
            {
                int c = 298 * (Y - 16);
                r = (c + 409 * V + 128) >> 8;
                g = (c - 100 * U - 208 * V + 128) >> 8;
                b = (c + 516 * U + 128) >> 8;
            }
            rgb[0] = r < 0 ? 0 : r > 255 ? 255 : r;
            rgb[1] = g < 0 ? 0 : g > 255 ? 255 : g;
            rgb[2] = b < 0 ? 0 : b > 255 ? 255 : b;
        }

        static void FitColorLens()
        {
            CoordinateMapper cm = mapper;
            long now = upTime.ElapsedMilliseconds;
            if (cm == null || colorLens != null || now - lensTriedAt < 2000) return;
            lensTriedAt = now;
            try
            {
                var pts = new List<CameraSpacePoint>();
                foreach (double z in new[] { 1.0, 1.5, 2.0, 2.5, 3.0, 4.0, 6.0 })
                    for (double ax = -0.65; ax <= 0.651; ax += 0.05)
                        for (double ay = -0.45; ay <= 0.451; ay += 0.05)
                            pts.Add(new CameraSpacePoint { X = (float)(ax * z), Y = (float)(ay * z), Z = (float)z });
                var all = pts.ToArray();
                var allCol = new ColorSpacePoint[all.Length];
                cm.MapCameraPointsToColorSpace(all, allCol);
                var cpl = new List<CameraSpacePoint>();
                var coll = new List<ColorSpacePoint>();
                for (int i = 0; i < all.Length; i++)
                {
                    double u = allCol[i].X, v = allCol[i].Y;
                    if (double.IsNaN(u) || double.IsInfinity(u) || double.IsNaN(v) || double.IsInfinity(v)) continue;
                    if (u < 0 || u >= colorW || v < 0 || v >= colorH) continue;
                    cpl.Add(all[i]);
                    coll.Add(allCol[i]);
                }
                if (cpl.Count < 200) return;                  // the sensor is not ready yet
                CameraSpacePoint[] cps = cpl.ToArray();
                ColorSpacePoint[] col = coll.ToArray();
                double[] cu = null, cv = null;
                double tz = 0, best = double.MaxValue;
                for (double step = 0.005, from = -0.1, to = 0.1; step >= 0.0001; step /= 10)
                {
                    double centre = tz;
                    for (double t = from; t <= to + 1e-9; t += step)
                    {
                        double[] a, c;
                        double e = Pinhole(cps, col, t, out a, out c);
                        if (e < best) { best = e; tz = t; cu = a; cv = c; }
                    }
                    from = tz - step;
                    to = tz + step;
                }
                if (cu == null || cv == null) return;
                double tx = -cu[2] / cu[1], ty = -cv[2] / cv[1];
                double pinholeFx = Math.Abs(cu[1]), pinholeFy = Math.Abs(cv[1]), rmsPin = best;
                var du = new double[4, 5];
                var dv = new double[4, 5];
                for (int i = 0; i < cps.Length; i++)
                {
                    double z = cps[i].Z - tz, x = (cps[i].X - tx) / z, y = (cps[i].Y - ty) / z, r2 = x * x + y * y;
                    Accumulate(du, new[] { 1, x, x * r2, x * r2 * r2 }, col[i].X);
                    Accumulate(dv, new[] { 1, y, y * r2, y * r2 * r2 }, col[i].Y);
                }
                double[] ku = Solve(du), kv = Solve(dv);
                if (ku == null || kv == null) return;
                double k1 = (ku[2] / ku[1] + kv[2] / kv[1]) / 2, k2 = (ku[3] / ku[1] + kv[3] / kv[1]) / 2;
                double sum = 0, worst = 0;
                for (int i = 0; i < cps.Length; i++)
                {
                    double z = cps[i].Z - tz, x = (cps[i].X - tx) / z, y = (cps[i].Y - ty) / z, r2 = x * x + y * y, f = 1 + k1 * r2 + k2 * r2 * r2;
                    double eu = ku[0] + ku[1] * x * f - col[i].X, ev = kv[0] + kv[1] * y * f - col[i].Y;
                    double e2 = eu * eu + ev * ev;
                    sum += e2;
                    worst = Math.Max(worst, Math.Sqrt(e2));
                }
                double rms = Math.Sqrt(sum / cps.Length);
                colorLens = new[] { Math.Abs(ku[1]), Math.Abs(kv[1]), ku[0], kv[0], tx, ty, rms, worst, cu[1] > 0 ? 1.0 : 0.0,
                                    k1, k2, pinholeFx, pinholeFy, rmsPin, tz };
                Console.WriteLine("Colour lens from the coordinate mapper (" + colorW + " x " + colorH + "): fx " + colorLens[0].ToString("0.0", Inv) +
                    ", fy " + colorLens[1].ToString("0.0", Inv) + ", centre " + ku[0].ToString("0.0", Inv) + ", " + kv[0].ToString("0.0", Inv) +
                    " px, k1 " + k1.ToString("0.0000", Inv) + ", k2 " + k2.ToString("0.0000", Inv) + ", fit within " + rms.ToString("0.00", Inv) +
                    " px (worst " + worst.ToString("0.00", Inv) + "; without distortion fx " + pinholeFx.ToString("0.0", Inv) + ", within " +
                    rmsPin.ToString("0.00", Inv) + " px), offset " + (tx * 100).ToString("0.0", Inv) + ", " + (ty * 100).ToString("0.0", Inv) + ", " +
                    (tz * 100).ToString("0.00", Inv) + " cm, frames " + (cu[1] > 0 ? "mirrored" : "not mirrored"));
            }
            catch (Exception e) { Console.WriteLine("Colour lens not found: " + e.Message); }
        }

        // Pinhole fit for one depth offset tz
        static double Pinhole(CameraSpacePoint[] cps, ColorSpacePoint[] col, double tz, out double[] cu, out double[] cv)
        {
            var su = new double[3, 4];
            var sv = new double[3, 4];
            for (int i = 0; i < cps.Length; i++)
            {
                double iz = 1.0 / (cps[i].Z - tz);
                Accumulate(su, new[] { 1, cps[i].X * iz, iz }, col[i].X);
                Accumulate(sv, new[] { 1, cps[i].Y * iz, iz }, col[i].Y);
            }
            cu = Solve(su);
            cv = Solve(sv);
            if (cu == null || cv == null) return double.MaxValue;
            double sum = 0;
            for (int i = 0; i < cps.Length; i++)
            {
                double iz = 1.0 / (cps[i].Z - tz);
                double eu = cu[0] + cu[1] * cps[i].X * iz + cu[2] * iz - col[i].X, ev = cv[0] + cv[1] * cps[i].Y * iz + cv[2] * iz - col[i].Y;
                sum += eu * eu + ev * ev;
            }
            return Math.Sqrt(sum / cps.Length);
        }

        static void Accumulate(double[,] s, double[] f, double y)
        {
            int n = f.Length;
            for (int i = 0; i < n; i++)
            {
                for (int j = 0; j < n; j++) s[i, j] += f[i] * f[j];
                s[i, n] += f[i] * y;
            }
        }

        static double[] Solve(double[,] m)
        {
            int n = m.GetLength(0);
            var a = (double[,])m.Clone();
            for (int c = 0; c < n; c++)
            {
                int best = c;
                for (int r = c + 1; r < n; r++) if (Math.Abs(a[r, c]) > Math.Abs(a[best, c])) best = r;
                if (Math.Abs(a[best, c]) < 1e-12) return null;
                for (int k = 0; k <= n; k++) { double t = a[c, k]; a[c, k] = a[best, k]; a[best, k] = t; }
                for (int r = 0; r < n; r++)
                {
                    if (r == c) continue;
                    double f = a[r, c] / a[c, c];
                    for (int k = c; k <= n; k++) a[r, k] -= f * a[c, k];
                }
            }
            var x = new double[n];
            for (int i = 0; i < n; i++) x[i] = a[i, n] / a[i, i];
            return x;
        }

        static int QueryInt(string query, string key, int fallback)
        {
            foreach (string part in query.Split('&'))
            {
                int eq = part.IndexOf('=');
                int v;
                if (eq > 0 && part.Substring(0, eq) == key && int.TryParse(part.Substring(eq + 1), NumberStyles.Integer, Inv, out v)) return v;
            }
            return fallback;
        }

        static bool Mirrored() { double[] L = colorLens; return L == null || L[8] > 0.5; }

        static void ServeColor(Stream s, string query)
        {
            Interlocked.Exchange(ref colorAsked, upTime.ElapsedMilliseconds);
            if (mode == "off" && offWhenAlone) SetMode("kinect");
            if (mode != "kinect")
            {
                Respond(s, 503, "text/plain", Encoding.ASCII.GetBytes("The Kinect is not on."));
                return;
            }
            FitColorLens();
            long deadline = upTime.ElapsedMilliseconds + 1500;
            while (true)
            {
                long at;
                bool have;
                lock (colorGate) { at = colorAt; have = colorRaw != null; }
                long now = upTime.ElapsedMilliseconds;
                if (have && now - at < 500) break;
                if (now > deadline || mode != "kinect")
                {
                    Respond(s, 503, "text/plain", Encoding.ASCII.GetBytes("No colour picture from the Kinect."));
                    return;
                }
                Thread.Sleep(10);
            }
            int W, H;
            lock (colorGate) { W = colorW; H = colorH; }
            int w = Math.Max(64, Math.Min(W, QueryInt(query, "w", W)));
            int q = Math.Max(30, Math.Min(95, QueryInt(query, "q", 80)));
            long seq, age;
            byte[] jpg = ColorJpeg(w, q, out seq, out age);
            if (jpg == null)
            {
                Respond(s, 503, "text/plain", Encoding.ASCII.GetBytes("No colour picture from the Kinect."));
                return;
            }
            Respond(s, 200, "image/jpeg", jpg, "X-Frame: " + seq.ToString(Inv) + "\r\nX-Age-Ms: " + age.ToString(Inv) +
                "\r\nX-Mirrored-Raw: " + (Mirrored() ? "1" : "0") + "\r\n");
        }

        static void ServeColorRaw(Stream s, string query)
        {
            Interlocked.Exchange(ref colorAsked, upTime.ElapsedMilliseconds);
            if (mode == "off" && offWhenAlone) SetMode("kinect");
            if (mode != "kinect")
            {
                Respond(s, 503, "text/plain", Encoding.ASCII.GetBytes("The Kinect is not on."));
                return;
            }
            FitColorLens();
            long after = QueryInt(query, "after", -1);
            long deadline = upTime.ElapsedMilliseconds + (after >= 0 ? 300 : 1500);
            byte[] raw = null;
            long seq = 0, at = 0;
            int W = 0, H = 0;
            while (true)
            {
                lock (colorGate)
                {
                    if (colorRaw != null && upTime.ElapsedMilliseconds - colorAt < 500 && colorSeq > after)
                    {
                        raw = new byte[colorRaw.Length];
                        Buffer.BlockCopy(colorRaw, 0, raw, 0, raw.Length);
                        seq = colorSeq;
                        at = colorAt;
                        W = colorW;
                        H = colorH;
                    }
                }
                if (raw != null) break;
                if (upTime.ElapsedMilliseconds > deadline || mode != "kinect")
                {
                    Respond(s, 503, "text/plain", Encoding.ASCII.GetBytes("No new colour frame from the Kinect."));
                    return;
                }
                Thread.Sleep(3);
            }
            long age = upTime.ElapsedMilliseconds - at;
            Respond(s, 200, "application/octet-stream", raw, "X-Frame: " + seq.ToString(Inv) + "\r\nX-Age-Ms: " + age.ToString(Inv) +
                "\r\nX-Width: " + W.ToString(Inv) + "\r\nX-Height: " + H.ToString(Inv) + "\r\nX-Format: YUY2\r\nX-Mirrored-Raw: " +
                (Mirrored() ? "1" : "0") + "\r\nX-Yuv-Range: " + (yuvFull ? "full" : "video") + "\r\n");
        }

        static byte[] ColorJpeg(int w, int q, out long seq, out long age)
        {
            byte[] raw;
            int W, H;
            long at;
            lock (colorGate)
            {
                seq = colorSeq;
                at = colorAt;
                W = colorW;
                H = colorH;
                raw = null;
            }
            age = upTime.ElapsedMilliseconds - at;
            lock (jpegGate)
                if (jpegCache != null && jpegSeq == seq && jpegW == w && jpegQ == q) return jpegCache;
            lock (colorGate)
            {
                if (colorRaw == null) return null;
                raw = new byte[colorRaw.Length];
                Buffer.BlockCopy(colorRaw, 0, raw, 0, raw.Length);
                seq = colorSeq;
                at = colorAt;
            }
            var clock = Stopwatch.StartNew();
            int h = Math.Max(1, (int)Math.Round(H * (double)w / W));
            bool flip = Mirrored();
            Tables(yuvFull);
            int[] tY = tabY, tRV = tabRV, tGU = tabGU, tGV = tabGV, tBU = tabBU;
            byte[] cl = clampTab;
            byte[] jpg;
            using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
            {
                BitmapData bd = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format24bppRgb);
                int stride = bd.Stride;
                var rows = new byte[stride * h];
                if (W == 2 * w && H == 2 * h)
                {
                    for (int oy = 0; oy < h; oy++)
                    {
                        int r0 = 2 * oy * W * 2, r1 = r0 + W * 2, o = oy * stride;
                        for (int ox = 0; ox < w; ox++)
                        {
                            int m4 = (flip ? w - 1 - ox : ox) * 4, b0 = r0 + m4, b1 = r1 + m4;
                            int Y = (raw[b0] + raw[b0 + 2] + raw[b1] + raw[b1 + 2] + 2) >> 2;
                            int U = (raw[b0 + 1] + raw[b1 + 1] + 1) >> 1, V = (raw[b0 + 3] + raw[b1 + 3] + 1) >> 1;
                            int y = tY[Y];
                            rows[o++] = cl[((y + tBU[U]) >> 8) + 384];
                            rows[o++] = cl[((y - tGU[U] - tGV[V]) >> 8) + 384];
                            rows[o++] = cl[((y + tRV[V]) >> 8) + 384];
                        }
                    }
                }
                else
                {
                    int n = Math.Max(1, Math.Min(3, (int)Math.Ceiling((double)W / w - 0.01))), count = n * n;
                    var xs = new int[w * n];
                    var ys = new int[h * n];
                    for (int ox = 0; ox < w; ox++)
                        for (int i = 0; i < n; i++)
                        {
                            int x = Math.Min(W - 1, (int)((ox + (i + 0.5) / n) * W / w));
                            xs[ox * n + i] = flip ? W - 1 - x : x;
                        }
                    for (int oy = 0; oy < h; oy++)
                        for (int j = 0; j < n; j++) ys[oy * n + j] = Math.Min(H - 1, (int)((oy + (j + 0.5) / n) * H / h));
                    for (int oy = 0; oy < h; oy++)
                    {
                        int o = oy * stride;
                        for (int ox = 0; ox < w; ox++)
                        {
                            int sy = 0, su = 0, sv = 0;
                            for (int j = 0; j < n; j++)
                            {
                                int row = ys[oy * n + j] * W * 2;
                                for (int i = 0; i < n; i++)
                                {
                                    int x = xs[ox * n + i];
                                    sy += raw[row + x * 2];
                                    int pair = row + (x & ~1) * 2;
                                    su += raw[pair + 1];
                                    sv += raw[pair + 3];
                                }
                            }
                            int U = su / count, V = sv / count, y = tY[sy / count];
                            rows[o++] = cl[((y + tBU[U]) >> 8) + 384];
                            rows[o++] = cl[((y - tGU[U] - tGV[V]) >> 8) + 384];
                            rows[o++] = cl[((y + tRV[V]) >> 8) + 384];
                        }
                    }
                }
                Marshal.Copy(rows, 0, bd.Scan0, rows.Length);
                bmp.UnlockBits(bd);
                double converted = clock.Elapsed.TotalMilliseconds;
                if (jpegCodec == null)
                    foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") jpegCodec = c;
                using (var ms = new MemoryStream(w * h / 4))
                using (var ep = new EncoderParameters(1))
                {
                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)q);
                    bmp.Save(ms, jpegCodec, ep);
                    jpg = ms.ToArray();
                }
                double total = clock.Elapsed.TotalMilliseconds;
                convertMs = convertMs <= 0 ? converted : convertMs * 0.9 + converted * 0.1;
                encodeMs = encodeMs <= 0 ? total - converted : encodeMs * 0.9 + (total - converted) * 0.1;
            }
            age = upTime.ElapsedMilliseconds - at;
            lock (jpegGate) { jpegCache = jpg; jpegSeq = seq; jpegW = w; jpegQ = q; }
            return jpg;
        }

        static int[] tabY, tabRV, tabGU, tabGV, tabBU;
        static readonly byte[] clampTab = MakeClamp();
        static bool tabFull;

        static byte[] MakeClamp()
        {
            var t = new byte[1024];
            for (int k = 0; k < 1024; k++) { int v = k - 384; t[k] = (byte)(v < 0 ? 0 : v > 255 ? 255 : v); }
            return t;
        }

        static void Tables(bool full)
        {
            if (tabY != null && tabFull == full) return;
            var y = new int[256]; var rv = new int[256]; var gu = new int[256]; var gv = new int[256]; var bu = new int[256];
            for (int i = 0; i < 256; i++)
            {
                int c = i - 128;
                if (full) { y[i] = (i << 8) + 128; rv[i] = 359 * c; gu[i] = 88 * c; gv[i] = 183 * c; bu[i] = 454 * c; }
                else { y[i] = 298 * (i - 16) + 128; rv[i] = 409 * c; gu[i] = 100 * c; gv[i] = 208 * c; bu[i] = 516 * c; }
            }
            tabRV = rv; tabGU = gu; tabGV = gv; tabBU = bu; tabFull = full; tabY = y;
        }

        static void ServeColorInfo(Stream s, string query)
        {
            FitColorLens();
            int W, H;
            long at;
            lock (colorGate) { W = colorW; H = colorH; at = colorAt; }
            int w = Math.Max(64, Math.Min(W, QueryInt(query, "w", W)));
            int h = Math.Max(1, (int)Math.Round(H * (double)w / W));
            double sx = (double)w / W, sy = (double)h / H;
            double[] L = colorLens;
            long age = upTime.ElapsedMilliseconds - at;
            bool fresh = age < 2000;
            var sb = new StringBuilder(600);
            sb.Append("{\"w\":").Append(w.ToString(Inv)).Append(",\"h\":").Append(h.ToString(Inv));
            if (L != null)
            {
                double cxRaw = L[8] > 0.5 ? (W - 1) - L[2] : L[2];
                sb.Append(",\"fx\":").Append((L[0] * sx).ToString("0.###", Inv)).Append(",\"fy\":").Append((L[1] * sy).ToString("0.###", Inv))
                  .Append(",\"cx\":").Append(((cxRaw + 0.5) * sx - 0.5).ToString("0.###", Inv))
                  .Append(",\"cy\":").Append(((L[3] + 0.5) * sy - 0.5).ToString("0.###", Inv))
                  .Append(",\"fit_rms_px\":").Append((L[6] * sx).ToString("0.###", Inv)).Append(",\"fit_max_px\":").Append((L[7] * sx).ToString("0.###", Inv))
                  .Append(",\"camera_from_kinect_m\":[").Append(L[4].ToString("0.####", Inv)).Append(',').Append(L[5].ToString("0.####", Inv))
                  .Append(',').Append(L[14].ToString("0.####", Inv)).Append(']')
                  .Append(",\"k1\":").Append(L[9].ToString("0.#####", Inv)).Append(",\"k2\":").Append(L[10].ToString("0.#####", Inv))
                  .Append(",\"fx_pinhole\":").Append((L[11] * sx).ToString("0.###", Inv)).Append(",\"fy_pinhole\":").Append((L[12] * sy).ToString("0.###", Inv))
                  .Append(",\"fit_pinhole_rms_px\":").Append((L[13] * sx).ToString("0.###", Inv))
                  .Append(",\"mirrored_raw\":").Append(L[8] > 0.5 ? "true" : "false").Append(",\"lens_from\":\"mapper\"");
            }
            else sb.Append(",\"fx\":0,\"fy\":0,\"cx\":0,\"cy\":0,\"mirrored_raw\":true,\"lens_from\":\"\"");
            sb.Append(",\"unmirrored\":true,\"full_w\":").Append(W.ToString(Inv)).Append(",\"full_h\":").Append(H.ToString(Inv))
              .Append(",\"available\":").Append(mode == "kinect" && sensorAvailable ? "true" : "false")
              .Append(",\"mode\":\"").Append(mode).Append('"')
              .Append(",\"fps\":").Append((fresh ? colorFps : 0).ToString("0.0", Inv))
              .Append(",\"age_ms\":").Append(colorAt < 0 ? "-1" : age.ToString(Inv))
              .Append(",\"exposure_ms\":").Append(exposureMs.ToString("0.0", Inv))
              .Append(",\"frame_interval_ms\":").Append(intervalMs.ToString("0.0", Inv))
              .Append(",\"gain\":").Append(colorGain.ToString("0.00", Inv))
              .Append(",\"convert_ms\":").Append(convertMs.ToString("0.0", Inv))
              .Append(",\"encode_ms\":").Append(encodeMs.ToString("0.0", Inv))
              .Append(",\"note\":\"").Append(Esc(yuvNote)).Append("\"}");
            Respond(s, 200, "application/json", Encoding.UTF8.GetBytes(sb.ToString()));
        }

        // Each body is a flat array of 25 joints in SDK JointType order
        static string FrameJson(string src, double t, float[] floor, List<string> ids, List<float[]> bodies, int main = 0)
        {
            var sb = new StringBuilder(256 + bodies.Count * 1600);
            sb.Append("{\"type\":\"frame\",\"src\":\"").Append(src).Append("\",\"t\":").Append(t.ToString("0.0", Inv)).Append(",\"floor\":[");
            for (int i = 0; i < 4; i++)
            {
                if (i > 0) sb.Append(',');
                sb.Append(F(floor[i]));
            }
            sb.Append("],\"main\":").Append(main.ToString(Inv)).Append(",\"bodies\":[");
            for (int b = 0; b < bodies.Count; b++)
            {
                if (b > 0) sb.Append(',');
                sb.Append("{\"id\":\"").Append(ids[b]).Append("\",\"j\":[");
                float[] j = bodies[b];
                for (int i = 0; i < j.Length; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append((i & 3) == 3 ? ((int)j[i]).ToString(Inv) : F(j[i]));
                }
                sb.Append("]}");
            }
            sb.Append("]}");
            lastBodies = bodies.Count;
            return sb.ToString();
        }

        static string F(float v) { return float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("0.####", Inv); }

        static string StatusJson()
        {
            int n;
            lock (clients) n = clients.Count;
            return "{\"type\":\"status\",\"mode\":\"" + mode + "\",\"available\":" + (sensorAvailable ? "true" : "false") +
                ",\"fps\":" + fps.ToString("0.0", Inv) + ",\"bodies\":" + lastBodies.ToString(Inv) + ",\"clients\":" + n.ToString(Inv) +
                ",\"note\":\"" + Esc(note) + "\"}";
        }

        static string Esc(string s) { return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\""); }
    }
}
