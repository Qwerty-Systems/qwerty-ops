FROM python:3.12-slim
WORKDIR /app
COPY pyproject.toml .
COPY app ./app
# Only job-pipeline-tool is a Python dependency of this app (for the
# Career screen's real wiring, app/jobpipe_client.py) -- KinectSuite is a
# separate .NET/WPF project also kept under vendor/ (see vendor/README.md)
# but irrelevant to this image, so it's deliberately not copied in here.
COPY vendor/job-pipeline-tool ./vendor/job-pipeline-tool
RUN pip install --no-cache-dir -e . \
 && if [ -f vendor/job-pipeline-tool/pyproject.toml ]; then \
      pip install --no-cache-dir -e ./vendor/job-pipeline-tool; \
    fi
ENV QWERTYOPS_HOME=/data
VOLUME ["/data"]
EXPOSE 8900
CMD ["uvicorn", "app.api:app", "--host", "0.0.0.0", "--port", "8900"]
