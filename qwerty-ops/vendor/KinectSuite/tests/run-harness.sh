#!/bin/bash
# Compiles and runs the agent harness with Mono's C# compiler (no Windows needed).
#   sudo apt install mono-mcs mono-runtime libmono-system-net-http4.0-cil
set -e
cd "$(dirname "$0")/.."
S=KinectSuite/Core
mkdir -p /tmp/kinect-harness
mcs -debug -nowarn:0168,0219,0414,0649,0169 -langversion:7 -out:/tmp/kinect-harness/harness.exe \
  -r:System.Net.Http.dll -r:System.Security.dll -r:System.Core.dll \
  tests/KinectSuite.AgentHarness/*.cs \
  $S/AppConfig.cs $S/Networking/MiniJson.cs $S/Ai/AiTool.cs $S/Ai/LlmClient.cs $S/Ai/Runtime/*.cs $S/Ai/Speech/*.cs
mono --debug /tmp/kinect-harness/harness.exe
