#!/usr/bin/env python3
from pathlib import Path
import logging
import sys


repository_root = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(repository_root))

from pi_receiver.web_setup import main


if __name__ == "__main__":
    logging.basicConfig(level=logging.INFO, format="%(asctime)s %(levelname)s %(message)s")
    main()
