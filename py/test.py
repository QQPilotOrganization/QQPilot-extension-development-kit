import os
from openai import OpenAI

client = OpenAI(
    api_key="1",   # 推荐通过环境变量配置，也可直接写死（不推荐）
    base_url="http://localhost:9600/v1")

response = client.chat.completions.create(
    model="deepseek-v4-flash",
    messages=[
        {"role": "system", "content": "You are a helpful assistant"},
        {"role": "user", "content": "Hello"},
    ],
    stream=False    # stream=False 非流式（一次性返回）、stream=True 流式（实时返回）
)

print(response)