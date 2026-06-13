"""Bounded LRU cache of parsed .mu files for the warm worker.

Parsing a .mu (disk read + binary decode by the standalone mu.py reader) yields
immutable model data -- a tree of plain Python objects, NOT Blender datablocks.
The build step reads that data to create fresh bpy meshes/objects but never mutates
it, so the parsed result is safe to reuse:

  * within one vessel  -- identical parts (4 fuel tanks, N struts) parse once;
  * across jobs         -- the warm worker wipes bpy state between jobs with
                           read_factory_settings, but this pure-Python cache
                           survives, so repeat renders skip the read+parse cost.

No Blender state is shared: every part still rebuilds its own bpy objects from the
cached data. Entries are keyed by absolute path and validated against file mtime so
a hot-swapped asset is re-read rather than served stale.
"""

import os
from collections import OrderedDict


class MuCache:
    """Least-recently-used cache of parsed Mu objects, bounded by entry count."""

    def __init__(self, max_entries=128):
        self._max = max(1, int(max_entries))
        self._entries = OrderedDict()  # abspath -> (mtime, mu)
        self.hits = 0
        self.misses = 0

    def get(self, mu_reader, filepath):
        """Return a parsed Mu for filepath, reading+caching it on a miss.

        Raises RuntimeError if the file is not a valid .mu (mirrors a direct read).
        """
        key = os.path.abspath(filepath)
        try:
            mtime = os.path.getmtime(key)
        except OSError:
            mtime = None

        cached = self._entries.get(key)
        if cached is not None and cached[0] == mtime:
            self._entries.move_to_end(key)
            self.hits += 1
            return cached[1]

        mu = mu_reader.Mu()
        if mu.read(key) is None:
            raise RuntimeError(f"Not a valid .mu file: {filepath}")

        self._entries[key] = (mtime, mu)
        self._entries.move_to_end(key)
        self.misses += 1
        while len(self._entries) > self._max:
            self._entries.popitem(last=False)
        return mu

    def stats(self):
        total = self.hits + self.misses
        return {
            "hits": self.hits,
            "misses": self.misses,
            "size": len(self._entries),
            "capacity": self._max,
            "hitRate": round(self.hits / total, 3) if total else 0.0,
        }
