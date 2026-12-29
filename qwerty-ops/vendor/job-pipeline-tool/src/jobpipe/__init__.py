"""jobpipe: a job application pipeline that people and AI agents can drive.

Typical use::

    from jobpipe import JobPipe
    jp = JobPipe()                      # data lives in $JOBPIPE_HOME or ~/.jobpipe
    jp.add_application(role="Senior Engineer", company="Acme", listing="...")
    jp.analyse("acme-senior-engineer")
    jp.draft_documents("acme-senior-engineer")

Nothing in this package ever submits an application. Submission needs an explicit
approval recorded by the candidate, and even then the browser helper only fills
fields and leaves the final click to the person.
"""

from .api import JobPipe

__all__ = ["JobPipe"]
__version__ = "0.1.0"
