// Initiates replica set rs0 once (idempotent) and waits until a primary is elected.
const config = {
  _id: "rs0",
  members: [
    { _id: 0, host: "mongo1:27017" },
    { _id: 1, host: "mongo2:27017" },
    { _id: 2, host: "mongo3:27017" },
  ],
};

try {
  rs.status();
  print("replica set rs0 is already initiated");
} catch (e) {
  if (e.codeName !== "NotYetInitialized") {
    throw e;
  }
  printjson(rs.initiate(config));
}

for (let i = 0; i < 60; i++) {
  const hello = db.hello();
  if (hello.primary) {
    print(`primary elected: ${hello.primary}`);
    quit(0);
  }
  sleep(1000);
}

print("no primary elected within 60s");
quit(1);
