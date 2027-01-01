import time

import cv2;
import mediapipe as mp
import socket
import json

HAND_CONNECTIONS = mp.tasks.vision.HandLandmarksConnections.HAND_CONNECTIONS

sock = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)

BaseOptions = mp.tasks.BaseOptions
HandLandmarker = mp.tasks.vision.HandLandmarker
HandLandmarkerOptions = mp.tasks.vision.HandLandmarkerOptions
VisionRunningMode = mp.tasks.vision.RunningMode

options = HandLandmarkerOptions(
    base_options=BaseOptions(model_asset_path='hand_landmarker.task'),
    running_mode=VisionRunningMode.VIDEO,
    num_hands=1
)
detector = HandLandmarker.create_from_options(options)

def flatten(landmarks):
    flat = []
    for landmark in landmarks:
        flat.append(round(landmark.x, 4))
        flat.append(round(landmark.y, 4))
        flat.append(round(landmark.z, 4))
    return flat


def draw_hand(frame, hand_landmarks):
    height, width = frame.shape[:2]

    points = []
    for landmark in hand_landmarks:
        x = int(landmark.x * width)
        y = int(landmark.y * height)
        points.append((x, y))

    for connection in HAND_CONNECTIONS:
        start = points[connection.start]
        end = points[connection.end]
        cv2.line(frame, start, end, (255, 255, 255), 2)

    for i, point in enumerate(points):
        if i == 8:
            # the tracked point: bigger and a different colour
            cv2.circle(frame, point, 5, (0, 255, 255), -1)
        else:
            # all the other points
            cv2.circle(frame, point, 2, (0, 255, 0), -1)


def main():
    # Initialize video capture
    cap = cv2.VideoCapture(0, cv2.CAP_DSHOW)
    if not cap.isOpened():
        print("Error: Could not open video stream.")
        return

    start = time.monotonic()
    t = 0
    seq = 0

    cv2.namedWindow('Video Stream', cv2.WINDOW_NORMAL)
    cv2.setWindowProperty('Video Stream', cv2.WND_PROP_TOPMOST, 1)

    while True:
        # Capture frame-by-frame
        ret, frame = cap.read()
        if not ret:
            print("Error: Could not read frame.")
            break

        t = int(time.time()*1000)
        seq = seq + 1

        frame = cv2.flip(frame, 1)

        imagem_rgb = cv2.cvtColor(frame, cv2.COLOR_BGR2RGB)

        mp_image = mp.Image(image_format=mp.ImageFormat.SRGB, data=imagem_rgb)

        timestamp_ms = int((time.monotonic() - start) * 1000)
        results = detector.detect_for_video(mp_image, timestamp_ms)
        if (results.hand_landmarks):
            ponta_indicador = results.hand_landmarks[0][8]
            pulso = results.hand_landmarks[0][0]
            normalized_landmarks = results.hand_landmarks[0]
            world_landmarks = results.hand_world_landmarks[0]
            hand_label =  results.handedness[0][0].category_name
            # In this setup MediaPipe reports the opposite hand (left hand -> "Right",
            # right hand -> "Left", checked 2026-12-14), so we swap it. Cause not
            # confirmed. The first packet after a hand appears can still be wrong.
            if hand_label == "Left":
                hand_label = "Right"
            else:
                hand_label = "Left"
            mensagem = json.dumps({"x": ponta_indicador.x, "y": ponta_indicador.y, "z": ponta_indicador.z, "t": t, "seq": seq, "v": 2, "hand": hand_label, "lm": flatten(normalized_landmarks), "wl": flatten(world_landmarks)})
            sock.sendto(mensagem.encode(), ("127.0.0.1", 5052))
            draw_hand(frame, results.hand_landmarks[0])
        else:
            cv2.putText(frame, "No hand detected", (50, 50), cv2.FONT_HERSHEY_SIMPLEX, 1, (0, 0, 255), 2)

        # Display the resulting frame
        cv2.imshow('Video Stream', frame)

        # Break the loop on 'q' key press
        if cv2.waitKey(1) & 0xFF == ord('q'):
            break

    # Release the capture and close windows
    cap.release()
    cv2.destroyAllWindows() 

if __name__ == "__main__":
    main()