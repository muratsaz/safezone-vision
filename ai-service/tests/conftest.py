import sys
from pathlib import Path

# Ensure `ai-service/` is importable as root when pytest is invoked from repository root
AI_SERVICE_ROOT = Path(__file__).resolve().parent.parent
if str(AI_SERVICE_ROOT) not in sys.path:
    sys.path.insert(0, str(AI_SERVICE_ROOT))
