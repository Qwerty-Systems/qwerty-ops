/*
  KinectSuiteBridge.ino

  Minimal Arduino-side counterpart to Core/Hardware/SerialDeviceController.cs.
  Parses newline-terminated text commands from the PC over USB serial and drives
  servos / digital outputs / PWM outputs accordingly. Designed to be easy to read
  and extend, not to be clever.

  Protocol (see SerialDeviceController.cs for the authoritative reference):
    SERVO:<channel>:<angle 0-180>
    LED:<channel>:<0|1>
    PWM:<channel>:<0-255>
    RAW:<anything>            (ignored by default - add your own handling)

  Wiring assumed by this example (change PIN maps below to match your build):
    Servo channel 0  -> pin 9
    Servo channel 1  -> pin 10
    LED/relay channel 0 -> pin 2
    LED/relay channel 1 -> pin 3
    PWM channel 0    -> pin 5  (must be a PWM-capable pin on your board)
    PWM channel 1    -> pin 6
*/

#include <Servo.h>

const int SERVO_PINS[] = {9, 10};
const int LED_PINS[]   = {2, 3};
const int PWM_PINS[]   = {5, 6};

Servo servos[sizeof(SERVO_PINS) / sizeof(int)];

String inputLine;

void setup() {
  Serial.begin(9600);

  for (unsigned int i = 0; i < sizeof(SERVO_PINS) / sizeof(int); i++) {
    servos[i].attach(SERVO_PINS[i]);
  }
  for (unsigned int i = 0; i < sizeof(LED_PINS) / sizeof(int); i++) {
    pinMode(LED_PINS[i], OUTPUT);
  }
  for (unsigned int i = 0; i < sizeof(PWM_PINS) / sizeof(int); i++) {
    pinMode(PWM_PINS[i], OUTPUT);
  }

  Serial.println("KinectSuiteBridge ready");
}

void loop() {
  while (Serial.available() > 0) {
    char c = (char)Serial.read();
    if (c == '\n') {
      handleCommand(inputLine);
      inputLine = "";
    } else if (c != '\r') {
      inputLine += c;
    }
  }
}

void handleCommand(String line) {
  line.trim();
  if (line.length() == 0) return;

  int firstColon = line.indexOf(':');
  if (firstColon < 0) return;

  String cmd = line.substring(0, firstColon);
  String rest = line.substring(firstColon + 1);

  if (cmd == "SERVO") {
    int secondColon = rest.indexOf(':');
    if (secondColon < 0) return;
    int channel = rest.substring(0, secondColon).toInt();
    int angle = rest.substring(secondColon + 1).toInt();
    angle = constrain(angle, 0, 180);
    if (channel >= 0 && channel < (int)(sizeof(SERVO_PINS) / sizeof(int))) {
      servos[channel].write(angle);
      Serial.print("OK SERVO "); Serial.print(channel); Serial.print(" "); Serial.println(angle);
    }
  } else if (cmd == "LED") {
    int secondColon = rest.indexOf(':');
    if (secondColon < 0) return;
    int channel = rest.substring(0, secondColon).toInt();
    int value = rest.substring(secondColon + 1).toInt();
    if (channel >= 0 && channel < (int)(sizeof(LED_PINS) / sizeof(int))) {
      digitalWrite(LED_PINS[channel], value ? HIGH : LOW);
      Serial.print("OK LED "); Serial.print(channel); Serial.print(" "); Serial.println(value);
    }
  } else if (cmd == "PWM") {
    int secondColon = rest.indexOf(':');
    if (secondColon < 0) return;
    int channel = rest.substring(0, secondColon).toInt();
    int value = constrain(rest.substring(secondColon + 1).toInt(), 0, 255);
    if (channel >= 0 && channel < (int)(sizeof(PWM_PINS) / sizeof(int))) {
      analogWrite(PWM_PINS[channel], value);
      Serial.print("OK PWM "); Serial.print(channel); Serial.print(" "); Serial.println(value);
    }
  } else if (cmd == "RAW") {
    // Extend here for custom commands.
    Serial.print("OK RAW "); Serial.println(rest);
  }
}
