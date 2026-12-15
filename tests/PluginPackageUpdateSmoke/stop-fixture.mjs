import http from 'node:http';
import fs from 'node:fs';
const ready = process.argv[2];
const server = http.createServer((_, response) => { response.setHeader('Content-Type', 'application/json'); response.end(JSON.stringify({ status: 'ok', version: 'unchanged', pid: process.pid })); });
server.listen(0, '127.0.0.1', () => fs.writeFileSync(ready, JSON.stringify({ url: `http://127.0.0.1:${server.address().port}/`, pid: process.pid })));
