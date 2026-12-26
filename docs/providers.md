# AI providers

Gander uses your own account with a model provider. Code goes straight from your server to the provider you choose.

![The list of providers](screenshots/providers.webp)

| Service | What you need |
| --- | --- |
| Anthropic | An API key |
| OpenAI | An API key |
| A server that works like OpenAI's, such as Ollama or vLLM | Its address. A key is optional |
| AWS Bedrock | An IAM role on the server, or an access key, and access to the model in your AWS account |

## Add a provider

Press **Add provider**, choose the service and enter the key.

![Adding a provider](screenshots/provider-add.webp)

- **Load models** lists what your account can use. You can also type a model id.
- **Reasoning effort** makes a model think longer. It finds more and costs more. Older models do not support it.
- **Test connection** sends a small request to check that everything works.
- **Base URL** is for a compatible server or a gateway. When you change it, enter the key again, so that a saved key is never sent to a new address by accident.

The first provider becomes the default. Repositories use the default provider and its model unless you choose another in their settings.

Keys are stored encrypted and are never shown again.

### Your own server

Choose **OpenAI** and set **Base URL**, such as `http://ollama.example.com:11434/v1`. `localhost` means the Gander container itself, so use an address the container can reach. For a server on the same computer with Docker Desktop, that is `http://host.docker.internal:11434/v1`.

Choose a model that can handle long input. Gander sends up to about 240,000 characters at once for a large pull request.

### AWS Bedrock

![The settings of a Bedrock provider](screenshots/provider-bedrock.webp)

Use **From the server** if Gander runs on AWS with an IAM role. Otherwise use an access key. The role or user needs this policy:

```json
{
  "Version": "2012-10-17",
  "Statement": [
    {
      "Effect": "Allow",
      "Action": ["bedrock:ListFoundationModels", "bedrock:ListInferenceProfiles", "bedrock:InvokeModel"],
      "Resource": "*"
    }
  ]
}
```

## Backup provider

A provider can have a backup that takes over when it fails, such as during an outage or when its quota runs out.

![A provider with a backup](screenshots/provider-edit.webp)

- The backup uses its own default model, for reviews and replies.
- The review page says when the backup was used, and why.
- Your code then goes to the backup provider as well, so only choose one you may send it to.
- Comparisons never use the backup, because they would no longer compare what you asked for.

## Prices

Providers do not tell Gander what a request cost. It estimates that from the tokens used and the prices under **Model prices** in Settings, in US dollars per million tokens. Anthropic list prices are filled in. For other models, add the id shown on a review and its input and output price. Without a price, a review shows no cost.

Prices apply to new reviews. The invoice from your provider is what counts.

## Budgets

Set a **monthly budget** in Settings to stop reviews when estimated spend reaches it. A repository can have a smaller one of its own, so a busy one does not use up everything.

- A month runs from the first day to the last, in UTC.
- Reviews that are not run are marked **Over budget**. They do not start by themselves next month. Start one by hand if you still want it.
- Models without a price do not count, so a budget does not limit them.
- Requests already sent can go slightly over.
- An [alert](administration.md#alerts) can tell you at 80% and when it runs out.

## What makes a review cost more

- Large pull requests
- **Send whole files**, **Send code that uses what changed** and **Double-check serious findings** in the [repository's settings](repositories.md#what-to-report)
- Higher reasoning effort
- Many small pushes, because each one is reviewed. Turn off **Review again on new commits** and use `/gander review` when you are ready
