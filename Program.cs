using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Collections.Concurrent;

namespace FileSender;

internal static class Program
{
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();
        Application.Run(new MainForm());
    }
}

sealed class MainForm : Form
{
    const int DiscoveryPort = 41732;
    const int HttpPort = 41733;
    readonly TabControl tabs = new() { Dock = DockStyle.Fill, Alignment = TabAlignment.Top };
    readonly Label sendInfo = new() { AutoSize = true, Padding = new Padding(12) };
    readonly Button pickButton = new() { Text = "Select file…", AutoSize = true };
    readonly Button shareButton = new() { Text = "Start sharing", AutoSize = true, Enabled = false };
    readonly ListView peers = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    readonly ListView offers = new() { View = View.Details, FullRowSelect = true, Dock = DockStyle.Fill };
    readonly Label receiveInfo = new() { AutoSize = true, Padding = new Padding(12), Text = "Searching this Wi-Fi network for shared files…" };
    string? selectedFile;
    string sessionId = "";
    DateTime startedAt;
    readonly ConcurrentDictionary<string, PeerState> peerState = new();
    readonly ConcurrentDictionary<string, Offer> currentOffers = new();
    UdpClient? udp;
    TcpListener? listener;
    CancellationTokenSource? active;
    System.Windows.Forms.Timer poll = new() { Interval = 500 };

    public MainForm()
    {
        Text = "File Sender"; Width = 700; Height = 470; MinimumSize = new Size(520, 360);
        StartPosition = FormStartPosition.CenterScreen;
        tabs.TabPages.Add(BuildSendTab()); tabs.TabPages.Add(BuildDownloadTab()); Controls.Add(tabs);
        pickButton.Click += (_, _) => PickFile(); shareButton.Click += async (_, _) => await ToggleSharing();
        offers.DoubleClick += async (_, _) => await DownloadSelected();
        poll.Tick += async (_, _) => await ProbeNetwork(); poll.Start();
        FormClosing += (_, _) => StopSharing();
    }

    TabPage BuildSendTab()
    {
        var page = new TabPage("Send");
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(20), ColumnCount = 1, RowCount = 4 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        sendInfo.Text = "Choose a file to share with devices running File Sender on this network.";
        var buttons = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill }; buttons.Controls.Add(pickButton); buttons.Controls.Add(shareButton);
        peers.Columns.Add("Devices that found this share", 560);
        panel.Controls.Add(sendInfo, 0, 0); panel.Controls.Add(buttons, 0, 1); panel.Controls.Add(new Label { Text = "Connected devices", AutoSize = true, Padding = new Padding(12, 14, 0, 6) }, 0, 2); panel.Controls.Add(peers, 0, 3);
        page.Controls.Add(panel); return page;
    }

    TabPage BuildDownloadTab()
    {
        var page = new TabPage("Download");
        offers.Columns.Add("Available files on this network", 510); offers.Columns.Add("Device", 140);
        var panel = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 2 };
        panel.RowStyles.Add(new RowStyle(SizeType.AutoSize)); panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        panel.Controls.Add(receiveInfo, 0, 0); panel.Controls.Add(offers, 0, 1); page.Controls.Add(panel); return page;
    }

    void PickFile()
    {
        using var dialog = new OpenFileDialog { Title = "Choose a file to share", CheckFileExists = true };
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        selectedFile = dialog.FileName; shareButton.Enabled = true;
        sendInfo.Text = $"Ready to share: {Path.GetFileName(selectedFile)} ({new FileInfo(selectedFile).Length:N0} bytes)";
    }

    async Task ToggleSharing()
    {
        if (active is not null) { StopSharing(); return; }
        if (selectedFile is null || !File.Exists(selectedFile)) return;
        active = new CancellationTokenSource(); sessionId = Guid.NewGuid().ToString("N"); startedAt = DateTime.UtcNow; peerState.Clear(); peers.Items.Clear();
        shareButton.Text = "Stop sharing"; pickButton.Enabled = false;
        try
        {
            listener = new TcpListener(IPAddress.Any, HttpPort); listener.Start();
            _ = ServeHttp(active.Token);
        }
        catch (Exception ex) { StopSharing(); MessageBox.Show(this, $"Could not open the local transfer port. Check Windows Firewall settings.\n\n{ex.Message}", "File Sender"); return; }
        sendInfo.Text = $"Sharing {Path.GetFileName(selectedFile)}. It stays available for at least 30 seconds and until every device found has downloaded it.";
        await Task.CompletedTask;
    }

    async Task ServeHttp(CancellationToken token)
    {
        while (!token.IsCancellationRequested && listener is not null)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(token); } catch { break; }
            _ = Task.Run(async () => await HandleRequest(client), token);
        }
    }

    async Task HandleRequest(TcpClient client)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream(); using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true);
                var request = await reader.ReadLineAsync(); if (request is null) return;
                string? header; do { header = await reader.ReadLineAsync(); } while (!String.IsNullOrEmpty(header));
                var path = request.Split(' ', StringSplitOptions.RemoveEmptyEntries).ElementAtOrDefault(1) ?? "/";
                var query = path.Contains('?') ? path[(path.IndexOf('?') + 1)..] : "";
                var action = QueryValue(query, "action"); var peerId = QueryValue(query, "device");
                if (action == "download" && QueryValue(query, "session") == sessionId && selectedFile is not null)
                {
                    var name = Path.GetFileName(selectedFile); var info = new FileInfo(selectedFile);
                    var response = Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: {info.Length}\r\nContent-Disposition: attachment; filename*=UTF-8''{Uri.EscapeDataString(name)}\r\nConnection: close\r\n\r\n");
                    await stream.WriteAsync(response); using var input = File.OpenRead(selectedFile); await input.CopyToAsync(stream);
                    RegisterPeer(peerId, $"{peerId} — downloaded {name}", true);
                }
                else if (action == "ack" && QueryValue(query, "session") == sessionId)
                {
                    RegisterPeer(peerId, $"{peerId} — downloaded", true); await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray());
                }
                else if (action == "ping" && QueryValue(query, "session") == sessionId)
                {
                    RegisterPeer(peerId, $"{peerId} — connected", false); await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Length: 2\r\nConnection: close\r\n\r\nOK"u8.ToArray());
                }
                else await stream.WriteAsync("HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"u8.ToArray());
            }
            catch { }
        }
    }

    static string QueryValue(string query, string key)
    {
        foreach (var item in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var pair = item.Split('=', 2); if (Uri.UnescapeDataString(pair[0].Replace('+', ' ')) == key)
                return pair.Length > 1 ? Uri.UnescapeDataString(pair[1].Replace('+', ' ')) : "";
        }
        return "";
    }

    void RegisterPeer(string id, string label, bool downloaded)
    {
        var item = peerState.GetOrAdd(id, key => new PeerState(key));
        item.LastSeen = DateTime.UtcNow; item.Downloaded |= downloaded;
        BeginInvoke(() =>
        {
            var existing = peers.Items.Cast<ListViewItem>().FirstOrDefault(x => x.Tag as string == id);
            var text = downloaded ? $"{id} — downloaded" : $"{id} — connected";
            if (existing is null) { existing = new ListViewItem(text) { Tag = id }; peers.Items.Add(existing); } else existing.Text = text;
        });
        _ = CheckStopCondition();
    }

    async Task CheckStopCondition()
    {
        await Task.Delay(250);
        if (active is not null && DateTime.UtcNow - startedAt >= TimeSpan.FromSeconds(30) && peerState.Values.All(p => p.Downloaded))
            BeginInvoke(StopSharing);
    }

    void StopSharing()
    {
        if (active is null) return;
        active.Cancel(); active.Dispose(); active = null;
        try { listener?.Stop(); } catch { } listener = null;
        shareButton.Text = "Start sharing"; pickButton.Enabled = true;
        sendInfo.Text = selectedFile is null ? "Choose a file to share with devices running File Sender on this network." : $"Ready to share: {Path.GetFileName(selectedFile)}";
    }

    async Task ProbeNetwork()
    {
        if (IsDisposed) return;
        try
        {
            if (udp is null) { udp = new UdpClient(DiscoveryPort) { EnableBroadcast = true }; udp.Client.ReceiveTimeout = 100; _ = ReceiveOffers(udp); }
            var bytes = Encoding.UTF8.GetBytes("FILE-SENDER-DISCOVER/1/" + Environment.MachineName); await udp.SendAsync(bytes, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            if (active is not null)
            {
                var hello = JsonSerializer.SerializeToUtf8Bytes(new Offer("FILE-SENDER-OFFER/1", sessionId, Environment.MachineName, Path.GetFileName(selectedFile!), new FileInfo(selectedFile!).Length, HttpPort));
                await udp.SendAsync(hello, new IPEndPoint(IPAddress.Broadcast, DiscoveryPort));
            }
            var old = currentOffers.Values.Where(o => DateTime.UtcNow - o.Seen > TimeSpan.FromSeconds(8)).Select(o => o.Session).ToArray();
            foreach (var id in old) currentOffers.TryRemove(id, out _);
            if (offers.InvokeRequired) offers.BeginInvoke(() => RefreshOffers()); else RefreshOffers();
        }
        catch { }
    }

    async Task ReceiveOffers(UdpClient client)
    {
        while (!IsDisposed)
        {
            UdpReceiveResult packet;
            try { packet = await client.ReceiveAsync(); } catch { break; }
            var text = Encoding.UTF8.GetString(packet.Buffer);
            if (text.StartsWith("FILE-SENDER-DISCOVER/1/", StringComparison.Ordinal) && active is not null)
            {
                try { var peer = text[("FILE-SENDER-DISCOVER/1/".Length)..]; if (!String.Equals(peer, Environment.MachineName, StringComparison.OrdinalIgnoreCase)) RegisterPeer(peer, peer + " — found", false); var host = packet.RemoteEndPoint.Address.ToString(); var u = new UdpClient(); var payload = JsonSerializer.SerializeToUtf8Bytes(new Offer("FILE-SENDER-OFFER/1", sessionId, Environment.MachineName, Path.GetFileName(selectedFile!), new FileInfo(selectedFile!).Length, HttpPort)); await u.SendAsync(payload, new IPEndPoint(IPAddress.Parse(host), DiscoveryPort)); u.Dispose(); } catch { }
                continue;
            }
            try
            {
                var offer = JsonSerializer.Deserialize<Offer>(packet.Buffer);
                if (offer?.Protocol == "FILE-SENDER-OFFER/1") { offer.Host = packet.RemoteEndPoint.Address.ToString(); offer.Seen = DateTime.UtcNow; currentOffers[offer.Session] = offer; }
            }
            catch { }
        }
    }

    void RefreshOffers()
    {
        offers.Items.Clear();
        foreach (var offer in currentOffers.Values)
        {
            var row = new ListViewItem($"{offer.Name} ({FormatSize(offer.Size)})") { Tag = offer };
            row.SubItems.Add(offer.Device); offers.Items.Add(row);
        }
    }

    async Task DownloadSelected()
    {
        if (offers.SelectedItems.Count == 0 || offers.SelectedItems[0].Tag is not Offer offer) return;
        using var save = new SaveFileDialog { FileName = offer.Name, Title = "Save shared file" };
        if (save.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using var response = await new HttpClient().GetAsync($"http://{offer.Host}:{offer.Port}/?action=download&session={Uri.EscapeDataString(offer.Session)}&device={Uri.EscapeDataString(Environment.MachineName)}", HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode(); await using var target = File.Create(save.FileName); await response.Content.CopyToAsync(target);
            receiveInfo.Text = $"Downloaded {Path.GetFileName(save.FileName)} to {save.FileName}";
            try { using var ack = await new HttpClient().GetAsync($"http://{offer.Host}:{offer.Port}/?action=ack&session={Uri.EscapeDataString(offer.Session)}&device={Uri.EscapeDataString(Environment.MachineName)}"); } catch { }
        }
        catch (Exception ex) { receiveInfo.Text = $"Download failed: {ex.Message}"; }
    }

    static string FormatSize(long n) => n < 1024 ? $"{n} B" : n < 1048576 ? $"{n / 1024d:0.#} KB" : n < 1073741824 ? $"{n / 1048576d:0.#} MB" : $"{n / 1073741824d:0.##} GB";
    sealed class PeerState(string id) { public string Id = id; public DateTime LastSeen; public volatile bool Downloaded; }
    sealed class Offer(string protocol, string session, string device, string name, long size, int port)
    {
        public string Protocol { get; set; } = protocol; public string Session { get; set; } = session; public string Device { get; set; } = device;
        public string Name { get; set; } = name; public long Size { get; set; } = size; public int Port { get; set; } = port;
        [System.Text.Json.Serialization.JsonIgnore] public string Host { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore] public DateTime Seen { get; set; }
    }
}
