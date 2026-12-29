"""Technology vocabulary used to read listings and fact-check documents.

Each canonical skill has aliases matched case-insensitively on word boundaries.
The vocabulary deliberately includes skills the candidate does NOT have, so a
listing that asks for Go or Rust is recognised as a gap rather than ignored.
"""

from __future__ import annotations

import re
from functools import lru_cache

VOCAB: dict[str, list[str]] = {
    # languages
    "TypeScript": ["typescript", "ts"],
    "JavaScript": ["javascript", "js", "es6", "ecmascript"],
    "Java": ["java"],
    "Kotlin": ["kotlin"],
    "Swift": ["swift", "swiftui"],
    "Objective-C": ["objective-c"],
    "Dart": ["dart"],
    "Python": ["python"],
    "PHP": ["php"],
    "Go": ["golang", "go"],
    "Rust": ["rust"],
    "Ruby": ["ruby"],
    "C#": ["c#", "csharp"],
    ".NET": [".net", "dotnet", "asp.net"],
    "C++": ["c++", "cpp"],
    "Scala": ["scala"],
    "Elixir": ["elixir", "phoenix"],
    "SQL": ["sql"],
    # frontend / mobile
    "React": ["react", "react.js", "reactjs"],
    "React Native": ["react native", "react-native"],
    "Next.js": ["next.js", "nextjs"],
    "Vue": ["vue", "vue.js", "vuejs", "nuxt"],
    "Angular": ["angular", "angularjs"],
    "Svelte": ["svelte", "sveltekit"],
    "SolidJS": ["solidjs", "solid.js"],
    "Flutter": ["flutter"],
    "Android": ["android"],
    "iOS": ["ios"],
    "HTML": ["html", "html5"],
    "CSS": ["css", "tailwind", "sass", "scss"],
    "Redux": ["redux"],
    # backend
    "Node.js": ["node.js", "nodejs", "node"],
    "NestJS": ["nestjs", "nest.js"],
    "Express": ["express", "express.js", "expressjs"],
    "Spring Boot": ["spring boot", "spring"],
    "Django": ["django"],
    "FastAPI": ["fastapi"],
    "Flask": ["flask"],
    "Laravel": ["laravel"],
    "Rails": ["rails", "ruby on rails"],
    "GraphQL": ["graphql", "apollo"],
    "gRPC": ["grpc"],
    "Microservices": ["microservices", "microservice", "service-oriented"],
    "Serverless": ["serverless", "lambda"],
    # data
    "PostgreSQL": ["postgresql", "postgres"],
    "MySQL": ["mysql", "mariadb"],
    "MongoDB": ["mongodb", "mongo"],
    "Redis": ["redis"],
    "Elasticsearch": ["elasticsearch", "opensearch"],
    "DynamoDB": ["dynamodb"],
    "Kafka": ["kafka"],
    "RabbitMQ": ["rabbitmq", "amqp"],
    "InfluxDB": ["influxdb", "time-series database", "timeseries database"],
    "Firebase": ["firebase", "firestore"],
    "Snowflake": ["snowflake"],
    "Spark": ["spark", "pyspark"],
    "Airflow": ["airflow"],
    "dbt": ["dbt"],
    # cloud / devops
    "AWS": ["aws", "amazon web services", "ec2", "s3", "amplify"],
    "GCP": ["gcp", "google cloud"],
    "Azure": ["azure"],
    "Terraform": ["terraform", "infrastructure as code", "iac"],
    "Pulumi": ["pulumi"],
    "Docker": ["docker", "containers", "containerization"],
    "Kubernetes": ["kubernetes", "k8s", "eks", "gke", "helm"],
    "GitLab": ["gitlab", "gitlab ci"],
    "GitHub Actions": ["github actions"],
    "Jenkins": ["jenkins"],
    "Ansible": ["ansible"],
    "Prometheus": ["prometheus"],
    "Grafana": ["grafana"],
    "Datadog": ["datadog"],
    "Kong": ["kong"],
    "Nginx": ["nginx"],
    "CI/CD": ["ci/cd", "cicd", "continuous integration", "continuous delivery", "continuous deployment"],
    "Linux": ["linux"],
    "Observability": ["observability", "monitoring"],
    # domains / practices
    "M-Pesa": ["m-pesa", "mpesa", "daraja"],
    "Payments": ["payments", "payment"],
    "Fintech": ["fintech", "financial services", "banking"],
    "IoT": ["iot", "internet of things", "sensors"],
    "Agritech": ["agritech", "agtech", "agriculture"],
    "Machine Learning": ["machine learning", "ml", "pytorch", "tensorflow"],
    "LLM": ["llm", "llms", "large language model", "genai", "generative ai", "openai", "langchain", "rag"],
    "ROS": ["ros", "ros2"],
    "Agile": ["agile", "scrum", "kanban"],
    "Leadership": ["leadership", "mentoring", "mentor", "people management", "lead a team", "led teams"],
    "Testing": ["unit testing", "tdd", "jest", "cypress", "playwright", "integration tests"],
}

# Honest framing for gaps: what real experience is closest to a missing skill.
NEAREST: dict[str, str] = {
    "Go": "backend services in Node.js (NestJS) and Java Spring Boot",
    "Rust": "backend services in Node.js (NestJS) and Java Spring Boot",
    "Kotlin": "Java Spring Boot services and Flutter mobile apps",
    "Swift": "cross-platform mobile apps in Flutter shipped to the App Store",
    "React Native": "React frontends and Flutter mobile apps",
    "Next.js": "React and TypeScript frontends",
    "Angular": "React, TypeScript and Vue frontends",
    "Svelte": "React, TypeScript and Vue frontends",
    "SolidJS": "React and TypeScript frontends (SolidJS uses the same JSX and reactive model)",
    "Django": "Python/Flask and NestJS backends",
    "FastAPI": "Python/Flask and NestJS backends",
    "Rails": "NestJS and Laravel backends",
    "Express": "Node.js backends with NestJS",
    "C#": "Java Spring Boot and TypeScript backends",
    ".NET": "Java Spring Boot and TypeScript backends",
    "MySQL": "PostgreSQL and MongoDB",
    "Redis": "PostgreSQL, MongoDB and Kafka-based real-time processing",
    "DynamoDB": "MongoDB and Firebase document stores on AWS",
    "Azure": "AWS and GCP infrastructure",
    "Pulumi": "infrastructure as code with Terraform",
    "Jenkins": "CI/CD with GitLab and GitHub Actions",
    "Datadog": "observability with Prometheus and Grafana",
    "Nginx": "the Kong gateway and reverse proxy",
    "Elasticsearch": "PostgreSQL, MongoDB and InfluxDB",
    "LLM": "no production LLM features on record; ask the candidate before claiming any",
}


# Short aliases that are also English words or substrings: match only in lower,
# Title or UPPER case as written, never mixed case inside prose.
_CASE_SENSITIVE = {"go", "ts", "ros", "ml", "ios", "rag", "dbt", "spring", "node", "kong", "lambda", "rust", "swift", "express", "spark"}


def _compile(alias: str) -> re.Pattern:
    if alias in _CASE_SENSITIVE:
        variants = {alias, alias.capitalize(), alias.upper()}
        body = "|".join(re.escape(v) for v in sorted(variants))
        return re.compile(rf"(?<![\w.+#-])(?:{body})(?![\w+#]|\.\w)")
    return re.compile(rf"(?<![\w.+#-]){re.escape(alias)}(?![\w+#]|\.\w)", re.IGNORECASE)


@lru_cache(maxsize=1)
def _compiled() -> list[tuple[str, re.Pattern]]:
    out = []
    for canonical, aliases in VOCAB.items():
        for alias in sorted(set(aliases + [canonical.lower()]), key=len, reverse=True):
            out.append((canonical, _compile(alias)))
    return out


def find_skills(text: str) -> list[str]:
    """Canonical skills mentioned in text, in first-seen order."""
    hits: dict[str, int] = {}
    for canonical, rx in _compiled():
        m = rx.search(text)
        if m and (canonical not in hits or m.start() < hits[canonical]):
            hits[canonical] = m.start()
    found = sorted(hits, key=hits.get)
    # "Go" is ambiguous in prose ("go live"); keep it only in a technical context.
    if "Go" in found and not re.search(
        r"(?i:\bgolang\b)|\bGo\s+(?:and|or)\s+[A-Z][a-z]*[A-Z]|\bGo\s+(?:and|or)\s+(?:Rust|Java|Python|Node|Kotlin|Scala)\b"
        r"|\bGo\s+(?:is\s+a\s+plus|experience|knowledge|skills)\b|\bGo\s*(?:lang|developer|engineer|backend|services?|microservices?|[,/)])|(?i:in|with|using|and|or|,)\s+Go\b",
        text,
    ):
        found.remove("Go")
    for word in ("Rust", "Swift", "Express", "Spark"):
        # Capitalised words at sentence start are usually prose, not tech.
        if word in found and not re.search(rf"(?<![.!?]\s)(?<!^)\b{word}\b|\b{word}(?:\.js|UI|\s+(?:and|or|,))", text):
            found.remove(word)
    return found


def profile_skills(profile: dict) -> set[str]:
    """All canonical skills the profile supports, from the skills block and every role."""
    names: set[str] = set()
    for group in (profile.get("skills") or {}).values():
        names.update(group)
    for job in profile.get("experience") or []:
        names.update(job.get("skills") or [])
        names.update(find_skills(" ".join(job.get("bullets") or [])))
    for project in profile.get("projects") or []:
        names.update(project.get("skills") or [])
    known = set(VOCAB)
    canon = set()
    for name in names:
        if name in known:
            canon.add(name)
        else:
            canon.update(find_skills(name) or [name])
    return canon
