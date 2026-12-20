namespace DeadlockTranslate;

// Borrowed references only. Program owns lifetimes and shutdown ordering.
internal sealed record ChatServices(
    ConfigStore Config, Terms Terms, JobEngine Engine,
    OutgoingService Outgoing, Translators Translators);
