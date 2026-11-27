import requests
import json
with open('../dest.json','r',encoding='utf8') as f:
    jsont: str=f.read()
    t=json.loads(jsont)
print(t)
requests.post("http://localhost:9600/v1/chat/completions",headers = {'User-Agent': 'Mozilla/5.0'},data=jsont)