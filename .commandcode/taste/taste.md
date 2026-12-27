# Taste

- Prefers code/performance changes to be made in an isolated git worktree on its own branch rather than directly in the main checkout. When the main working tree carries uncommitted WIP, keep that WIP and the checkout's HEAD, index, and working tree undisturbed; do not require the user to manually commit or stash first, and avoid pushing or merging to main without explicit approval. Confidence: 0.6
