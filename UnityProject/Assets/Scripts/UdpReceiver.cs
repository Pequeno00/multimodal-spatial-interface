using System.Net.Sockets;
using System.Net;
using System.Text;
using UnityEngine;
using System.Threading;
using System;
using System.IO;

public class UdpReceiver : MonoBehaviour
{
    private const float CameraFps = 30f;
    private UdpClient udpClient;
    private Thread receiveThread;
    private string receivedData;
    private long receivedArrivalMs;
    private object dataLock = new object();
    private int port = 5052;
    private volatile bool isRunning;
    private Vector3 targetPosition;
    private Vector3 rawTarget;

    [SerializeField] private float minX, maxX, minY, maxY;
    [SerializeField] private float smoothing = 13f;
    [SerializeField] private float followSmoothing = 60f;
    [SerializeField] private bool recordData = true;

    private long arrivalLatencySum = 0;
    private long updateLatencySum = 0;
    private int packetCount = 0;
    private int previousSeq = -1;
    private string lastHand;
    private int lostFrames = 0;
    private const int LogWindow = 30;

    StringBuilder sb = new StringBuilder();
    private int rowCount = 0;

    
    [System.Serializable]
    public class HandData
    {
        public float x;
        public float y;
        public float z;
        public long t;
        public int seq;
        public int v;
        public string hand;
        public float[] wl;
        public float[] lm;
    }

    [SerializeField] private FilterMode filterMode = FilterMode.OneEuro;
    [SerializeField] private float minCutoff = 1.2f;
    [SerializeField] private float beta = 1.5f;
    [SerializeField] private float dCutoff = 1.0f;
    [SerializeField] private float yLimit = 1.0f;

    private OneEuroFilter filterX;
    private OneEuroFilter filterY;

    public enum FilterMode
    {
        Exponential,
        OneEuro
    }

    void Start()
    {
        sb.AppendLine("seq,gap,t_capture,t_arrival,t_update,target_x,target_y,pos_x,pos_y,smoothing,filter,min_cutoff,beta,follow_smoothing,y_limit");
        isRunning = true;
        udpClient = new UdpClient(port);
        targetPosition = transform.position;
        rawTarget = targetPosition;
        receiveThread = new Thread(ReceiveLoop);
        receiveThread.IsBackground = true;
        receiveThread.Start();
        filterX = new OneEuroFilter(minCutoff, beta, dCutoff);
        filterY = new OneEuroFilter(minCutoff, beta, dCutoff);
    }

    private void ReceiveLoop()
    {
        IPEndPoint remoteEndPoint = new IPEndPoint(IPAddress.Any, port);
        while (isRunning)
        {
            try
            {
                byte[] data = udpClient.Receive(ref remoteEndPoint);
                long arrivalTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                string message = Encoding.UTF8.GetString(data);
                lock (dataLock)
                {
                    receivedData = message;
                    receivedArrivalMs = arrivalTimeMs;
                }
            }
            catch (SocketException ex)
            {
                if (isRunning)
                {
                    Debug.LogError("Socket exception: " + ex.Message);
                }
                break;
            }
            catch (System.Exception ex)
            {
                if (isRunning)
                {
                    Debug.LogError("Exception: " + ex.Message);
                }
                break;
            }
        }
    }

    private void Update()
    {
        float alpha = 1 - Mathf.Exp(-smoothing * Time.deltaTime);
        float followAlpha = 1 - Mathf.Exp(-followSmoothing * Time.deltaTime);
        string dataToProcess = null;
        long arrivalTimeMs = 0;
        lock (dataLock)
        {
            if (!string.IsNullOrEmpty(receivedData))
            {
                dataToProcess = receivedData;
                receivedData = null; // Clear after processing
                arrivalTimeMs = receivedArrivalMs;
            }
        }
        string rowStart = null;
        if (dataToProcess != null)
        {
            rowStart = ProcessData(dataToProcess, arrivalTimeMs);
        }
        if (filterMode == FilterMode.Exponential)
        {
            transform.position = Vector3.Lerp(transform.position, targetPosition, alpha);
        }
        else if (filterMode == FilterMode.OneEuro)
        {
            transform.position = Vector3.Lerp(transform.position, targetPosition, followAlpha);
        }
        if (rowStart != null)
        {
            if (recordData)
            {
                sb.AppendLine(FormattableString.Invariant($"{rowStart},{rawTarget.x:F4},{rawTarget.y:F4},{transform.position.x:F4},{transform.position.y:F4},{smoothing},{filterMode},{minCutoff},{beta},{followSmoothing},{yLimit}"));
                rowCount++;
            }
        }
    }

    private string ProcessData(string data, long arrivalTimeMs)
    {
        try
        {   
            long updateTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            int gap = 0;
            HandData handData = JsonUtility.FromJson<HandData>(data);
            rawTarget = new Vector3(Mathf.Lerp(minX, maxX, handData.x), Mathf.Lerp(minY, maxY, 1 - Mathf.InverseLerp(0, yLimit, handData.y)), rawTarget.z);

            bool hasLandmarks = handData.wl != null && handData.lm != null && handData.wl.Length == 63 && handData.lm.Length == 63;

            if (!hasLandmarks)
            {
                Debug.LogWarning($"Received data with invalid wl or lm arrays. Seq: {handData.seq}");
            }
            if (hasLandmarks && handData.hand != lastHand)
            {
                Debug.Log($"Processing hand data. Seq: {handData.seq}, lm.Length: {handData.lm?.Length}, wl.Length: {handData.wl?.Length}");
                lastHand = handData.hand;
            }

            if (previousSeq != -1 && handData.seq > previousSeq + 1)
            {
                lostFrames += handData.seq - previousSeq - 1;
                gap = handData.seq - previousSeq - 1;
            }
            else if (handData.seq <= previousSeq)
            {
                Debug.LogWarning($"Sender reset detected. Previous seq: {previousSeq}, Current seq: {handData.seq}");
                filterX.Reset();
                filterY.Reset();
            }

            float dt = (handData.seq - previousSeq) / CameraFps;
            if (filterMode == FilterMode.OneEuro)
            {
                targetPosition = new Vector3(filterX.Filter(rawTarget.x, dt), filterY.Filter(rawTarget.y, dt), rawTarget.z);
            }
            else
            {
                targetPosition = rawTarget;
            }

            previousSeq = handData.seq;

            long arrivalLatencyMs = arrivalTimeMs - handData.t;
            long updateLatencyMs = updateTimeMs - handData.t;
            arrivalLatencySum += arrivalLatencyMs;
            updateLatencySum += updateLatencyMs;
            packetCount++;

            if (packetCount >= LogWindow)
            {
                double averageArrivalLatency = (double)arrivalLatencySum / packetCount;
                double averageUpdateLatency = (double)updateLatencySum / packetCount;
                Debug.Log($"[latency] arrival {averageArrivalLatency:F1} ms | update {averageUpdateLatency:F1} ms | last seq {handData.seq} | lost {lostFrames}");
                arrivalLatencySum = 0;
                updateLatencySum = 0;
                packetCount = 0;
                lostFrames = 0;
            }
            return $"{handData.seq},{gap},{handData.t},{arrivalTimeMs},{updateTimeMs}";
        }
        catch (System.Exception ex)
        {
            Debug.LogError("Failed to process data: " + ex.Message);
            return null;
        }
    }

    private void OnDestroy()
    {
        isRunning = false;
        if (udpClient != null)
        {
            udpClient.Close();
        }
        if (rowCount > 0)
        {
            string folder = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "..", "analysis", "data"));
            try
            {
                Directory.CreateDirectory(folder);
                string suffix;
                if (filterMode == FilterMode.OneEuro)
                {
                    suffix = FormattableString.Invariant($"oe_mc{minCutoff}_b{beta}_f{followSmoothing}");
                }
                else
                {
                    suffix = FormattableString.Invariant($"s{smoothing}");
                }
                string fileName = FormattableString.Invariant($"hand_data_{DateTime.Now:yyyyMMdd_HHmmss}_{suffix}.csv");
                string path = Path.Combine(folder, fileName);
                File.WriteAllText(path, sb.ToString());
                Debug.Log($"Data saved to {path}");
            }
            catch (Exception ex)
            {
                Debug.LogError($"Failed to save data to {folder}: {ex.Message}");
            }
        }
    }
}

