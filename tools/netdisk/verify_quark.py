# SPDX-License-Identifier: AGPL-3.0-or-later
"""Opt-in, bounded public sample verification using systemd-injected credentials."""
import asyncio
import json
import os
from pathlib import Path
from urllib.parse import urlsplit

import aiohttp

from core import Adapter, ShareError, USER_AGENTS, private_config


async def main():
    credentials = private_config(str(Path(os.environ['CREDENTIALS_DIRECTORY']) / 'accounts'))
    adapter = Adapter(credentials)
    root = await adapter.list_share('https://pan.quark.cn/s/8d2c3101def8')
    directory = next(i for i in root['items'] if i['is_dir'])
    listing = await adapter.browse(root['reference'], directory['id'])
    item = next(i for i in listing['items'] if not i['is_dir'] and
                i['name'] == 'Python猫资源分享总目录.txt' and i['size'] == 1065)
    print('public_sample_selected', flush=True)
    linked = await adapter.link(listing['reference'], item['id'])
    host = urlsplit(linked['url']).hostname
    print(json.dumps({'direct_link_returned': True, 'download_host': host}), flush=True)
    # Never forward account cookies to third-party download domains.
    headers = {'User-Agent': USER_AGENTS['quark'], 'Referer': 'https://pan.quark.cn/'}
    if host == 'quark.cn' or host.endswith('.quark.cn'):
        headers['Cookie'] = credentials['accounts']['quark']['cookie']
    async with aiohttp.ClientSession(timeout=aiohttp.ClientTimeout(total=30),
                                    cookie_jar=aiohttp.DummyCookieJar()) as session:
        async with session.get(linked['url'], headers=headers, allow_redirects=False) as response:
            if response.status != 200:
                raise ShareError('download_http_' + str(response.status))
            raw = bytearray()
            async for chunk in response.content.iter_chunked(2048):
                raw.extend(chunk)
                if len(raw) > 4096:
                    raise ShareError('download_exceeds_sample_size')
    if len(raw) != item['size']:
        raise ShareError('download_size_mismatch')
    try:
        content = raw.decode('utf-8-sig')
    except UnicodeError:
        raise ShareError('sample_not_utf8') from None
    if 'Python' not in content or '<html' in content.lower():
        raise ShareError('sample_content_mismatch')
    print(json.dumps({'verified': True, 'bytes': len(raw), 'utf8': True,
                      'downloaded_to_memory_only': True}), flush=True)


if __name__ == '__main__':
    try:
        asyncio.run(main())
    except ShareError as exc:
        print(str(exc), flush=True)
        raise SystemExit(1) from None
    except Exception:
        print('verification_incomplete', flush=True)
        raise SystemExit(1) from None
