# Workflow CLI guidance

## Code documentation

- Document every class, record, interface, property, and method in source and test code with a concise XML comment.
- Explain the member's purpose and relevant context or rationale, not just its name or implementation.
- Document positional record parameters and primary constructor parameters where their roles need context.
- Add a contextual comment to local functions, which cannot use member XML documentation.
- Update comments when behavior or intent changes.

## Design and maintenance

- Keep each piece of information in one authoritative location.
- Discover or reuse existing metadata rather than maintaining parallel lists or copied descriptions.
- Avoid shotgun surgery: a routine addition should not require scattered, unrelated edits.

## Commits

- Make commits small and focused using the conventional commit format.
- No matter what branch you are working on make sure you commit each unit of work you complete before doing the next, this could be multiple commits in a agent loop or one per loop both are acceptable.