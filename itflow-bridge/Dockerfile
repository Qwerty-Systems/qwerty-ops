FROM python:3.12-slim
WORKDIR /app
COPY requirements.txt .
RUN pip install --no-cache-dir -r requirements.txt
COPY itflow_client.py mcp_server.py ./
EXPOSE 8902
CMD ["python", "mcp_server.py", "--http"]
