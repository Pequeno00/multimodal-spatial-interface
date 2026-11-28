using System.Net.Sockets;
using System.Net;
using System.Text;
using UnityEngine;
using System.Threading;
using System;

public class UdpReceiver : MonoBehaviour
{
    private UdpClient udpClient;
    private Thread receiveThread;
    private string receivedData;
    private long receivedArrivalMs;
    private object dataLock = new object();
    private int port = 5052;
    private volatile bool isRunning;
    private Vector3 targetPosition;
    [SerializeField] private float minX, maxX, minY, maxY;
    [SerializeField] private float smoothing = 13f;

    private long arrivalLatencySum = 0;
    private long updateLatencySum = 0;
    private int packetCount = 0;
    private int previousSeq = -1;
    private int lostFrames = 0;

    private const int LogWindow = 30;
    
    [System.Serializable]
    public class HandData
    {
        public float x;
        public float y;
        public float z;
        public long t;
        public int seq;
    }

    void Start()
    {
        isRunning = true;
        udpClient = new UdpClient(port);
        targetPosition = transform.position;
        receiveThread = new Thread(ReceiveLoop);
        receiveThread.IsBackground = true;
        receiveThread.Start();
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
        if (dataToProcess != null)
        {
            ProcessData(dataToProcess, arrivalTimeMs);
        }
        transform.position = Vector3.Lerp(transform.position, targetPosition, alpha);
    }

    private void ProcessData(string data, long arrivalTimeMs)
    {
        try
        {   
            long updateTimeMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            HandData handData = JsonUtility.FromJson<HandData>(data);
            targetPosition = new Vector3(Mathf.Lerp(minX, maxX, handData.x), Mathf.Lerp(minY, maxY, 1 - handData.y), targetPosition.z);

            if (previousSeq != -1 && handData.seq > previousSeq + 1)
            {
                lostFrames += handData.seq - previousSeq - 1;
            }
            else if (handData.seq <= previousSeq)
            {
                Debug.LogWarning($"Sender reset detected. Previous seq: {previousSeq}, Current seq: {handData.seq}");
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
        }
        catch (System.Exception ex)
        {
            Debug.LogError("Failed to process data: " + ex.Message);
        }
    }

    private void OnDestroy()
    {
        isRunning = false;
        if (udpClient != null)
        {
            udpClient.Close();
        }
    }
}

