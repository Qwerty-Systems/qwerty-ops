FROM python:3.12-slim
WORKDIR /app
COPY pyproject.toml .
COPY app ./app
RUN pip install --no-cache-dir -e .
ENV QWERTYOPS_HOME=/data
VOLUME ["/data"]
EXPOSE 8900
CMD ["uvicorn", "app.api:app", "--host", "0.0.0.0", "--port", "8900"]
