FROM python:3.12-slim
WORKDIR /app
COPY pyproject.toml .
COPY app ./app
COPY vendor ./vendor
RUN pip install --no-cache-dir -e . \
 && if [ -f vendor/job-pipeline-tool/pyproject.toml ]; then \
      pip install --no-cache-dir -e ./vendor/job-pipeline-tool; \
    fi
# vendor/job-pipeline-tool isn't in this repo (it's your own personal job
# search tool, not something to publish here) -- drop its source there
# yourself before building if you want the Career screen's real jobpipe
# wiring (app/jobpipe_client.py). See vendor/README.md. Without it, the
# image still builds fine and Career just shows its honest stub.
ENV QWERTYOPS_HOME=/data
VOLUME ["/data"]
EXPOSE 8900
CMD ["uvicorn", "app.api:app", "--host", "0.0.0.0", "--port", "8900"]
